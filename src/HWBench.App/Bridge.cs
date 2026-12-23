using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using HWBench.Core;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace HWBench.App;

/// <summary>Troca mensagens JSON entre a interface e o núcleo.</summary>
public sealed class Bridge
{
    private readonly Window _window;
    private readonly MonitorEngine _engine;
    private readonly SessionStore _store;
    private readonly bool _demo;
    private CoreWebView2? _web;

    public Bridge(Window window, MonitorEngine engine, SessionStore store, bool demo)
    {
        (_window, _engine, _store, _demo) = (window, engine, store, demo);
        engine.StateChanged += s => Push("state", s);
        engine.CatalogChanged += c => Push("catalog", c);
        engine.Ticked += t => Push("tick", t);
        engine.RecordingChanged += r => Push("recording", r);
        engine.AutoStopped += m =>
        {
            System.Media.SystemSounds.Asterisk.Play();
            Push("autoStopped", m);
        };
        engine.Failed += m => Push("error", m);
    }

    public void Attach(CoreWebView2 web)
    {
        _web = web;
        web.WebMessageReceived += async (_, e) => await Handle(e.WebMessageAsJson);
    }

    private void Push(string type, object? data)
    {
        var json = JsonSerializer.Serialize(new { type, data }, SessionStore.Json);
        _window.Dispatcher.BeginInvoke(() => Post(json));
    }

    private void Post(string json)
    {
        try { _web?.PostWebMessageAsJson(json); }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException) { /* janela fechando */ }
    }

    private sealed record Request(int Id, string Cmd, JsonElement Args);

    private async Task Handle(string message)
    {
        var id = 0;
        string json;
        try
        {
            var request = JsonSerializer.Deserialize<Request>(message, SessionStore.Json)!;
            id = request.Id;
            var data = await Run(request.Cmd, request.Args);
            json = await Task.Run(() => JsonSerializer.Serialize(new { type = "reply", id, ok = true, data }, SessionStore.Json));
        }
        catch (Exception e)
        {
            var text = e switch
            {
                FileNotFoundException => "Este registro não existe mais na pasta.",
                UnauthorizedAccessException => "O Windows não permitiu acessar o arquivo.",
                InvalidDataException or JsonException => "O arquivo deste registro está danificado.",
                _ => e.Message,
            };
            json = JsonSerializer.Serialize(new { type = "reply", id, ok = false, error = text }, SessionStore.Json);
        }
        Post(json);
    }

    private async Task<object?> Run(string cmd, JsonElement a)
    {
        switch (cmd)
        {
            case "init":
                _engine.Start(); // Só agora, para o gráfico e as estatísticas começarem juntos.
                var (state, catalog, recording) = _engine.Current;
                return new { demo = _demo, state, catalog, recording };
            case "start":
                return _engine.StartRecording(new RecordingRequest(Name(a), Text(a, "note", 2000), Ambient(a), Limit(a)));
            case "stop":
                return await Task.Run(() => _engine.StopRecording());
            case "list":
                return await Task.Run(() =>
                {
                    var active = _engine.Current.Recording?.Id;
                    var sessions = _store.List(out var unreadable).Where(m => m.Id != active).ToList();
                    return new { sessions, unreadable };
                });
            case "load":
                return await Task.Run(() => _store.Load(Id(a, "id")));
            case "update":
                return await Task.Run(() => _store.Update(Id(a, "id"), Name(a), Text(a, "note", 2000), Ambient(a)));
            case "compare":
                return await Task.Run(() =>
                {
                    var before = _store.Load(Id(a, "before"));
                    var after = _store.Load(Id(a, "after"));
                    return new { result = Comparer.Compare(before, after), before = before.Data, after = after.Data };
                });
            case "delete":
                var path = _store.PathOf(Id(a, "id"));
                await Task.Run(() => FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin));
                return null;
            case "export":
                return await Export(Id(a, "id"));
            case "openFolder":
                Directory.CreateDirectory(_store.Folder);
                Process.Start(new ProcessStartInfo(_store.Folder) { UseShellExecute = true })?.Dispose();
                return null;
            default:
                throw new InvalidOperationException("Comando desconhecido: " + cmd);
        }
    }

    private async Task<string?> Export(string id)
    {
        var session = await Task.Run(() => _store.Load(id));
        var safe = string.Concat(session.Meta.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c));
        var dialog = new SaveFileDialog { Filter = "Planilha CSV|*.csv", FileName = safe + ".csv", AddExtension = true };
        if (dialog.ShowDialog(_window) != true) return null;
        await Task.Run(() => CsvExporter.Write(session, dialog.FileName));
        return dialog.FileName;
    }

    private static string Text(JsonElement a, string name, int max)
    {
        var text = a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
        return text.Length <= max ? text : text[..max];
    }

    private static string Id(JsonElement a, string name) => Text(a, name, 100);

    private static string Name(JsonElement a)
    {
        var name = Text(a, "name", 120);
        return name.Length > 0 ? name : $"Registro de {DateTime.Now:dd/MM HH:mm}";
    }

    private static double? Number(JsonElement a, string name) =>
        a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static double? Ambient(JsonElement a) => Number(a, "ambient") switch
    {
        null => null,
        >= -20 and <= 60 and var t => Math.Round(t, 1),
        _ => throw new InvalidOperationException("A temperatura ambiente precisa ficar entre −20 e 60 °C."),
    };

    private static double? Limit(JsonElement a) => Number(a, "limitSeconds") is { } s and > 0 ? s : null;
}
