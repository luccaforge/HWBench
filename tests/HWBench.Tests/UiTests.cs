using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using HWBench.Core;

namespace HWBench.Tests;

/// <summary>Abre o programa de verdade em modo de demonstração, em uma pasta própria, e usa a interface como o usuário.</summary>
public class UiTests
{
    private const string Start = "#recorder .btn.primary", Stop = "#recorder .btn.stop";
    private const string Toasts = "[...document.querySelectorAll('.toast')].map(t => t.textContent).join('|')";

    [Fact]
    public async Task Clique_duplo_grava_e_salva_sem_erro_e_o_cabecalho_cabe()
    {
        await using var app = await RunningApp.Open();
        await app.Click(Start, 2);
        await app.Until($"!!document.querySelector('{Stop}:not(:disabled)')");
        Assert.Equal("", await app.Eval(Toasts));

        // Largura mínima da janela, com todos os avisos à mostra e uma gravação longa.
        await app.Send("Emulation.setDeviceMetricsOverride", new { width = 704, height = 520, deviceScaleFactor = 1, mobile = false });
        await app.Eval("document.querySelector('#update-badge').hidden = false; document.querySelector('#rec-badge b').textContent = '10:00:00'");
        Assert.Equal("True", await app.Eval("(e => e.scrollWidth <= e.clientWidth)(document.querySelector('.top'))"));
        await app.Send("Emulation.clearDeviceMetricsOverride", new { });

        await app.Until("Number(document.querySelector('#recorder .about span').textContent.match(/, (\\d+) leitura/)?.[1]) > 1");
        await app.Eval("(f => { f.requestSubmit(); f.requestSubmit(); })(document.querySelector('#recorder'))");
        await app.Until("!document.querySelector('#record').hidden");
        Assert.StartsWith("Registro salvo", await app.Eval(Toasts));
        Assert.DoesNotContain("|", await app.Eval(Toasts));
    }

    [Fact]
    public async Task Interface_volta_depois_de_cair_e_a_gravacao_continua()
    {
        await using var app = await RunningApp.Open();
        await app.Click(Start);
        const string recording = "!document.querySelector('#rec-badge').hidden && !!document.querySelector('#recorder .btn.stop')";
        await app.Until(recording);

        await app.Crash("Page.crash");
        await app.Until(recording);

        app.Process.CloseMainWindow(); // vai para a bandeja, e a queda acontece com a janela escondida
        await app.Crash("Browser.crash");
        await app.Until(recording);
        Assert.False(app.Process.HasExited);
    }

    [Fact]
    public async Task Fechar_com_o_segundo_plano_desligado_salva_a_gravacao()
    {
        await using var app = await RunningApp.Open(new AppSettings { KeepInBackground = false });
        await app.Click(Start);
        await app.Until("/, [1-9]\\d* leitura/.test(document.querySelector('#recorder .about span')?.textContent)");
        app.Process.CloseMainWindow();
        await app.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False(Assert.Single(new SessionStore(Path.Combine(app.Folder, "registros")).List(out _)).Partial);
    }

    private sealed class RunningApp : IAsyncDisposable
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };
        private readonly TempFolder _folder = new();
        private readonly int _port = FreePort();
        private ClientWebSocket? _socket;
        private int _id;

        public Process Process { get; private set; } = null!;
        public string Folder => _folder.Path;

        public static async Task<RunningApp> Open(AppSettings? settings = null)
        {
            var app = new RunningApp();
            if (settings is not null) new SettingsStore(Path.Combine(app.Folder, "config.json")).Update(_ => settings);
            // tests/HWBench.Tests/bin/<config>/<alvo> e src/HWBench.App/bin/<config>/<alvo> têm a mesma forma.
            var exe = Path.Combine(AppContext.BaseDirectory.Replace(Path.Combine("tests", "HWBench.Tests"), Path.Combine("src", "HWBench.App")), "HWBench.exe");
            var info = new ProcessStartInfo(exe, "--demo") { UseShellExecute = false };
            info.Environment["HWBENCH_DADOS"] = app.Folder;
            info.Environment["HWBENCH_PORTA"] = app._port.ToString();
            app.Process = Process.Start(info)!;
            await app.Until("document.querySelector('#recorder .btn.primary')?.disabled === false");
            return app;
        }

        private static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private async Task Connect(CancellationToken ct)
        {
            var pages = await Http.GetFromJsonAsync<JsonElement>($"http://127.0.0.1:{_port}/json", ct);
            var page = pages.EnumerateArray().First(p => p.GetProperty("url").GetString()!.Contains("hwbench.local"));
            _socket = new ClientWebSocket();
            await _socket.ConnectAsync(new Uri(page.GetProperty("webSocketDebuggerUrl").GetString()!), ct);
        }

        public async Task<JsonElement> Send(string method, object args)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (_socket is null) await Connect(limit.Token);
            var id = ++_id;
            await _socket!.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = args }), WebSocketMessageType.Text, true, limit.Token);
            var buffer = new byte[64 * 1024];
            while (true)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult part;
                do
                {
                    part = await _socket.ReceiveAsync(buffer, limit.Token);
                    if (part.MessageType == WebSocketMessageType.Close) throw new WebSocketException("A página fechou.");
                    message.Write(buffer, 0, part.Count);
                } while (!part.EndOfMessage);
                var reply = JsonSerializer.Deserialize<JsonElement>(message.ToArray());
                if (reply.TryGetProperty("id", out var n) && n.GetInt32() == id) return reply;
            }
        }

        public async Task<string> Eval(string script)
        {
            var reply = await Send("Runtime.evaluate", new { expression = script, returnByValue = true });
            return reply.GetProperty("result").GetProperty("result").TryGetProperty("value", out var v) ? v.ToString() : "";
        }

        /// <summary>Espera a condição valer, reconectando se a página tiver sido refeita.</summary>
        public async Task Until(string condition)
        {
            var watch = Stopwatch.StartNew();
            Exception? last = null;
            while (watch.Elapsed < TimeSpan.FromSeconds(40))
            {
                try { if (await Eval(condition) == "True") return; }
                catch (Exception e) when (e is WebSocketException or HttpRequestException or OperationCanceledException or InvalidOperationException or KeyNotFoundException)
                {
                    last = e;
                    Disconnect();
                }
                await Task.Delay(200);
            }
            throw new TimeoutException($"Não aconteceu a tempo: {condition}\n{Describe()}", last);
        }

        /// <summary>O estado do programa, para entender uma falha que só acontece no GitHub.</summary>
        private string Describe()
        {
            Process.Refresh();
            var log = Path.Combine(Folder, "erros.log");
            return (Process.HasExited ? $"Programa encerrado com o código {Process.ExitCode}." : $"Programa aberto, janela \"{Process.MainWindowTitle}\", respondendo: {Process.Responding}.")
                + $"\nProcessos do WebView2: {System.Diagnostics.Process.GetProcessesByName("msedgewebview2").Length}. Pasta: {string.Join(", ", Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName))}"
                + $"\nerros.log: {(File.Exists(log) ? File.ReadAllText(log) : "vazio")}";
        }

        public async Task Click(string selector, int times = 1)
        {
            var at = (await Eval($"(r => [r.x + r.width / 2, r.y + r.height / 2].map(Math.round).join())(document.querySelector('{selector}').getBoundingClientRect())")).Split(',').Select(int.Parse).ToArray();
            for (var i = 1; i <= times; i++)
            {
                foreach (var type in new[] { "mousePressed", "mouseReleased" })
                    await Send("Input.dispatchMouseEvent", new { type, x = at[0], y = at[1], button = "left", clickCount = i });
                if (i < times) await Task.Delay(150);
            }
        }

        public async Task Crash(string method)
        {
            try { await Send(method, new { }); }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException) { /* caiu, como esperado */ }
            Disconnect();
        }

        private void Disconnect()
        {
            _socket?.Dispose();
            _socket = null;
        }

        public async ValueTask DisposeAsync()
        {
            Disconnect();
            if (!Process.HasExited) Process.Kill(entireProcessTree: true);
            await Process.WaitForExitAsync();
            // Os processos do navegador ainda seguram a pasta por um instante.
            for (var i = 0; ; i++)
            {
                try { _folder.Dispose(); return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (i == 40) return;
                    await Task.Delay(250);
                }
            }
        }
    }
}
