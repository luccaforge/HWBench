using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace HWBench.Core;

public enum UpdatePhase { Idle, Checking, Downloading, Ready, UpToDate, Failed }

public sealed record UpdateStatus(UpdatePhase Phase, string? Version = null, int Percent = 0, string? Error = null);

public sealed record Release(Version Version, string Url, string Sha256);

/// <summary>
/// Procura uma versão nova na última release do GitHub e baixa o instalador.
/// Só aceita o arquivo do próprio repositório, e só depois de conferir o SHA-256 informado pelo GitHub.
/// </summary>
public sealed class Updater(HttpClient http, Version current, string folder)
{
    public const string Repo = "luccaforge/HWBench";
    public const string AssetName = "HWBench-Setup.exe";
    public const string ReleasesPage = $"https://github.com/{Repo}/releases";
    private const string ApiUrl = $"https://api.github.com/repos/{Repo}/releases/latest";

    private int _busy;
    private Release? _ready;

    public event Action<UpdateStatus>? Changed;
    public UpdateStatus Status { get; private set; } = new(UpdatePhase.Idle);
    /// <summary>Instalador conferido e pronto para rodar.</summary>
    public string? InstallerPath { get; private set; }

    /// <summary>Procura e já baixa. Não lança erros: o resultado fica em <see cref="Status"/>.</summary>
    public async Task CheckAsync()
    {
        if (InstallerPath is not null || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            // O limite cobre também um download que para no meio.
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            Set(new(UpdatePhase.Checking));
            var release = await Latest(limit.Token);
            if (release is null || release.Version <= current)
            {
                CleanUp();
                Set(new(UpdatePhase.UpToDate));
                return;
            }
            var path = await Download(release, limit.Token);
            (_ready, InstallerPath) = (release, path);
            Set(new(UpdatePhase.Ready, release.Version.ToString(3), 100));
        }
        catch (Exception e)
        {
            Set(new(UpdatePhase.Failed, Error: e switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => "O GitHub limitou as consultas por enquanto. Tente mais tarde.",
                HttpRequestException or HttpIOException or OperationCanceledException => "Não foi possível falar com o GitHub. Confira a internet e tente de novo.",
                InvalidDataException => e.Message,
                JsonException => "A resposta do GitHub não pôde ser lida.",
                _ => "Não foi possível baixar a atualização: " + ErrorText.Of(e),
            }));
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// <summary>
    /// Confere de novo o instalador e o devolve aberto: até ser fechado, ninguém consegue trocar o arquivo.
    /// Nulo se ele sumiu ou mudou desde o download.
    /// </summary>
    public FileStream? OpenVerifiedInstaller()
    {
        if (_ready is null || InstallerPath is null) return null;
        FileStream? file = null;
        try
        {
            file = new FileStream(InstallerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Matches(SHA256.HashData(file), _ready)) return file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        file?.Dispose();
        (_ready, InstallerPath) = (null, null); // libera uma nova busca
        Set(new(UpdatePhase.Failed, Error: "O instalador baixado sumiu ou mudou. Procure a atualização de novo."));
        return null;
    }

    /// <summary>Apaga a sobra da atualização anterior. Se o instalador ainda estiver fechando, fica para a próxima busca.</summary>
    private void CleanUp()
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private async Task<Release?> Latest(CancellationToken ct)
    {
        using var response = await http.GetAsync(ApiUrl, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null; // nenhuma release publicada
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct));
    }

    public static Release Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!Version.TryParse(Text(root, "tag_name")?.TrimStart('v'), out var v)) throw new InvalidDataException("A versão publicada no GitHub tem um número inválido.");
        var version = new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var asset in assets.EnumerateArray())
            {
                if (Text(asset, "name") != AssetName) continue;
                var url = Text(asset, "browser_download_url");
                var digest = Text(asset, "digest");
                if (url?.StartsWith(ReleasesPage + "/download/", StringComparison.OrdinalIgnoreCase) == true && digest?.StartsWith("sha256:", StringComparison.Ordinal) == true)
                    return new Release(version, url, digest["sha256:".Length..]);
            }
        throw new InvalidDataException("A versão publicada no GitHub está sem um instalador válido.");
    }

    private async Task<string> Download(Release release, CancellationToken ct)
    {
        var version = release.Version.ToString(3);
        var path = Path.Combine(folder, $"HWBench-Setup-{version}.exe");
        if (File.Exists(path))
        {
            await using (var ready = File.OpenRead(path))
                if (Matches(await SHA256.HashDataAsync(ready, ct), release)) return path;
        }

        Set(new(UpdatePhase.Downloading, version));
        Directory.CreateDirectory(folder);
        var part = path + ".part";
        using var response = await http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var input = await response.Content.ReadAsStreamAsync(ct))
        await using (var output = File.Create(part))
        {
            var buffer = new byte[128 * 1024];
            var total = response.Content.Headers.ContentLength ?? 0;
            long done = 0;
            for (int n, shown = 0; (n = await input.ReadAsync(buffer, ct)) > 0;)
            {
                hash.AppendData(buffer, 0, n);
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
                done += n;
                var percent = total > 0 ? (int)(done * 100 / total) : 0;
                if (percent != shown) Set(new(UpdatePhase.Downloading, version, shown = percent));
            }
        }
        if (!Matches(hash.GetHashAndReset(), release))
        {
            File.Delete(part);
            throw new InvalidDataException("O arquivo baixado não passou na conferência de integridade e foi descartado.");
        }
        File.Move(part, path, overwrite: true);
        return path;
    }

    private static bool Matches(byte[] hash, Release release) => Convert.ToHexString(hash).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase);

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private void Set(UpdateStatus status)
    {
        Status = status;
        Changed?.Invoke(status);
    }
}
