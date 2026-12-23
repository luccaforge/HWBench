using System.Text.Json;

namespace HWBench.Core;

public sealed record AppSettings
{
    /// <summary>Fechar a janela só esconde o programa ao lado do relógio.</summary>
    public bool KeepInBackground { get; init; } = true;
    public bool AutoUpdate { get; init; } = true;
    /// <summary>O aviso de que o programa continua aberto aparece só na primeira vez.</summary>
    public bool BackgroundHintShown { get; init; }
}

/// <summary>Guarda as configurações em um arquivo JSON. Arquivo ausente ou estragado vale como o padrão.</summary>
public sealed class SettingsStore(string path)
{
    private readonly Lock _gate = new();
    private AppSettings? _current;

    public AppSettings Current { get { lock (_gate) return _current ??= Read(); } }

    public AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        lock (_gate)
        {
            var next = change(Current);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(next, SessionStore.Json));
            File.Move(path + ".tmp", path, overwrite: true);
            return _current = next;
        }
    }

    private AppSettings Read()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), SessionStore.Json) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
}
