using System.Net;
using System.Security.Cryptography;
using System.Text;
using HWBench.Core;

namespace HWBench.Tests;

public class UpdaterTests
{
    private static readonly byte[] Setup = Encoding.UTF8.GetBytes("instalador novo");
    private static readonly string Hash = Convert.ToHexString(SHA256.HashData(Setup)).ToLowerInvariant();
    private const string GoodUrl = Updater.ReleasesPage + "/download/v1.2.0/HWBench-Setup.exe";

    private static string Json(string tag = "v1.2.0", string url = GoodUrl, string? digest = null) =>
        $$"""{"tag_name":"{{tag}}","assets":[{"name":"outro.zip"},{"name":"HWBench-Setup.exe","browser_download_url":"{{url}}","digest":"{{digest ?? "sha256:" + Hash}}"}]}""";

    private sealed class FakeGitHub(string json, HttpStatusCode code = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Downloads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Host == "api.github.com") return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(json) });
            Downloads++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Setup) });
        }
    }

    private static Updater Create(HttpMessageHandler handler, TempFolder dir, string current = "1.1.0") =>
        new(new HttpClient(handler), Version.Parse(current), Path.Combine(dir.Path, "atualizacao"));

    [Fact]
    public async Task Baixa_a_versao_nova_e_reaproveita_o_arquivo_conferido()
    {
        using var dir = new TempFolder();
        var github = new FakeGitHub(Json());
        var updater = Create(github, dir);
        await updater.CheckAsync();
        Assert.Equal(new UpdateStatus(UpdatePhase.Ready, "1.2.0", 100), updater.Status);
        Assert.Equal(Setup, File.ReadAllBytes(updater.InstallerPath!));

        var reopened = Create(github, dir);
        await reopened.CheckAsync();
        Assert.Equal(UpdatePhase.Ready, reopened.Status.Phase);
        Assert.Equal(1, github.Downloads);
    }

    [Theory]
    [InlineData("1.2.0")]
    [InlineData("1.10.0")]
    public async Task Nao_troca_por_versao_igual_ou_antiga_e_limpa_a_sobra(string current)
    {
        using var dir = new TempFolder();
        var folder = Directory.CreateDirectory(Path.Combine(dir.Path, "atualizacao"));
        var github = new FakeGitHub(Json());
        var updater = Create(github, dir, current);
        await updater.CheckAsync();
        Assert.Equal(UpdatePhase.UpToDate, updater.Status.Phase);
        Assert.Null(updater.InstallerPath);
        Assert.Equal(0, github.Downloads);
        folder.Refresh();
        Assert.False(folder.Exists);
    }

    [Fact]
    public async Task Descarta_arquivo_que_nao_confere()
    {
        using var dir = new TempFolder();
        var updater = Create(new FakeGitHub(Json(digest: "sha256:" + new string('0', 64))), dir);
        await updater.CheckAsync();
        Assert.Equal(UpdatePhase.Failed, updater.Status.Phase);
        Assert.Null(updater.InstallerPath);
        Assert.Empty(Directory.GetFiles(dir.Path, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Falha_do_servidor_vira_mensagem_e_permite_tentar_de_novo()
    {
        using var dir = new TempFolder();
        var updater = Create(new FakeGitHub("", HttpStatusCode.InternalServerError), dir);
        await updater.CheckAsync();
        await updater.CheckAsync();
        Assert.Equal(UpdatePhase.Failed, updater.Status.Phase);
        Assert.NotNull(updater.Status.Error);

        var none = Create(new FakeGitHub("", HttpStatusCode.NotFound), dir);
        await none.CheckAsync();
        Assert.Equal(UpdatePhase.UpToDate, none.Status.Phase);
    }

    [Fact]
    public void Recusa_endereco_de_fora_versao_invalida_e_falta_de_hash()
    {
        Assert.Throws<InvalidDataException>(() => Updater.Parse(Json(url: "https://github.com/outro/HWBench/releases/download/v1/HWBench-Setup.exe")));
        Assert.Throws<InvalidDataException>(() => Updater.Parse(Json(url: "http://github.com/luccaforge/HWBench/releases/download/v1/HWBench-Setup.exe")));
        Assert.Throws<InvalidDataException>(() => Updater.Parse(Json(tag: "ultima")));
        Assert.Throws<InvalidDataException>(() => Updater.Parse(Json(digest: "")));
        Assert.Equal(new Version(1, 3, 0), Updater.Parse(Json(tag: "v1.3")).Version);
    }

    [Fact]
    public void Configuracoes_voltam_iguais_e_arquivo_estragado_vira_padrao()
    {
        using var dir = new TempFolder();
        var path = Path.Combine(dir.Path, "config.json");
        Assert.Equal(new AppSettings(), new SettingsStore(path).Current);
        new SettingsStore(path).Update(s => s with { KeepInBackground = false });
        Assert.Equal(new AppSettings { KeepInBackground = false }, new SettingsStore(path).Current);
        File.WriteAllText(path, "{estragado");
        Assert.Equal(new AppSettings(), new SettingsStore(path).Current);
    }

    [Fact]
    public async Task Sobra_em_uso_nao_vira_falha()
    {
        using var dir = new TempFolder();
        var folder = Directory.CreateDirectory(Path.Combine(dir.Path, "atualizacao")).FullName;
        using var running = new FileStream(Path.Combine(folder, "HWBench-Setup-1.2.0.exe"), FileMode.Create, FileAccess.Write, FileShare.Read);
        var updater = Create(new FakeGitHub(Json()), dir, "1.2.0");
        await updater.CheckAsync();
        Assert.Equal(UpdatePhase.UpToDate, updater.Status.Phase);
    }

    [Fact]
    public async Task Confere_o_instalador_de_novo_antes_de_executar()
    {
        using var dir = new TempFolder();
        var github = new FakeGitHub(Json());
        var updater = Create(github, dir);
        Assert.Null(updater.OpenVerifiedInstaller());
        await updater.CheckAsync();
        var path = updater.InstallerPath!;
        using (var open = updater.OpenVerifiedInstaller())
        {
            Assert.NotNull(open);
            Assert.ThrowsAny<IOException>(() => File.WriteAllText(path, "trocado")); // travado enquanto está aberto
        }
        File.WriteAllText(path, "trocado");
        Assert.Null(updater.OpenVerifiedInstaller());
        Assert.Equal(UpdatePhase.Failed, updater.Status.Phase);

        await updater.CheckAsync(); // baixa outra vez no lugar do arquivo trocado
        Assert.Equal(2, github.Downloads);
        using var again = updater.OpenVerifiedInstaller();
        Assert.NotNull(again);
    }
}
