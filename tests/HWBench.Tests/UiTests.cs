using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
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

    [Fact]
    public async Task Volta_da_bandeja_com_a_tela_e_o_historico_iguais()
    {
        await using var app = await RunningApp.Open(sleepSeconds: 1);
        await app.Until("!!document.querySelector('#live-charts button.who')"); // o gráfico só existe depois da primeira leitura
        await app.Eval("""
            const type = (s, v) => { const e = document.querySelector(s); e.value = v; e.dispatchEvent(new Event('input')); };
            type('#recorder input', 'Meu rascunho'); type('#recorder .ambient input', '25,5'); type('#live-table input', 'core');
            document.querySelector('#live-charts button.who').click();
            """);
        const string screen = "JSON.stringify([...document.querySelectorAll('#recorder input, #live-table input, #live-table select')].map(e => e.value))"
            + " + [...document.querySelectorAll('#live-table tr.sensor:not([hidden]) .pick, #live-charts .who')].map(e => e.textContent + e.getAttribute('aria-pressed')).join()";
        var before = await app.Eval(screen);
        Assert.Contains("Meu rascunho", before);
        Assert.Contains("true", before);

        // Texto ainda não salvo ou diálogo aberto: o navegador precisa continuar.
        await app.Eval("document.querySelector('#dialog').showModal()");
        app.Process.CloseMainWindow();
        await Task.Delay(3000);
        await app.Eval("document.querySelector('#dialog').close()");

        await app.UntilAsleep();
        await Task.Delay(3000);
        app.Reveal();
        await app.Until("typeof pageState === 'function' && !!pageState()");
        Assert.Equal(before, await app.Eval(screen));

        await app.Eval("""
            chrome.webview.addEventListener('message', e => { if (e.data.id === -1) window.answer = e.data.data.history.times; });
            chrome.webview.postMessage({ id: -1, cmd: 'init', args: { full: true } });
            """);
        await app.Until("!!window.answer");
        Assert.Equal("True", await app.Eval("answer.length > 6 && answer.every((t, i) => !i || t - answer[i - 1] < 2600)"));
    }

    [Fact]
    public async Task Gravacao_que_termina_com_a_interface_fechada_aparece_na_volta()
    {
        await using var app = await RunningApp.Open(sleepSeconds: 1);
        await app.Eval("chrome.webview.postMessage({ id: -1, cmd: 'start', args: { name: 'Na bandeja', limitSeconds: 8 } })");
        await app.Until("!document.querySelector('#rec-badge').hidden");
        app.Process.CloseMainWindow();
        await app.UntilAsleep();
        var store = new SessionStore(Path.Combine(app.Folder, "registros"));
        for (var i = 0; i < 100 && store.List(out _).Count == 0; i++) await Task.Delay(200);
        Assert.False(Assert.Single(store.List(out _)).Partial);

        app.Reveal();
        await app.Until("!document.querySelector('#record').hidden && !!document.querySelector('#record .panel')");
        Assert.Equal("Registro salvo: Na bandeja", await app.Eval(Toasts));
        Assert.Equal("True", await app.Eval("document.querySelector('#rec-badge').hidden"));

        app.Process.CloseMainWindow();
        await app.UntilAsleep();
        app.Reveal();
        await app.Until("!document.querySelector('#record').hidden && document.querySelector('#record input')?.value === 'Na bandeja'");
    }

    [Fact]
    public async Task Registros_comparacao_e_configuracoes_voltam_iguais()
    {
        await using var app = await RunningApp.Open(sleepSeconds: 1);
        var store = new SessionStore(Path.Combine(app.Folder, "registros"));
        var temp = Make.Sensor("GPU Temperature");
        var spot = Make.Sensor("GPU Hot Spot Temperature");
        for (var i = 0; i < 3; i++) store.Save(Make.Session(25, 60, (temp, 70 - i), (spot, 80 - i)));

        const string screen = "[...document.querySelectorAll('main > section:not([hidden])')].map(s => s.id + s.innerText"
            + " + [...s.querySelectorAll('input, select')].map(e => e.type === 'checkbox' ? e.checked : e.value).join()"
            + " + [...s.querySelectorAll('.pick')].map(e => e.getAttribute('aria-pressed')).join()).join()";
        async Task ComesBack(string view)
        {
            Assert.StartsWith(view, await app.Eval(screen));
            var before = await app.Eval(screen);
            app.Process.CloseMainWindow();
            await app.UntilAsleep();
            app.Reveal();
            await app.Until("typeof pageState === 'function' && !!pageState()");
            Assert.Equal(before, await app.Eval(screen));
            Assert.Equal("", await app.Eval(Toasts));
        }

        await app.Eval("document.querySelector('[data-view=records]').click()");
        await app.Until("document.querySelectorAll('#records input').length === 3");
        await app.Eval("[...document.querySelectorAll('#records input')].filter((_, i) => i !== 1).forEach(e => e.click())");
        await ComesBack("records");

        await app.Eval("document.querySelector('#records .btn.primary').click()");
        await app.Until("document.querySelectorAll('#compare .pick').length === 2 && !!document.querySelector('#compare .panel')");
        await app.Eval("document.querySelector('#compare .pick[aria-pressed=false]').click(); (e => { e.value = 'spot'; e.dispatchEvent(new Event('input')); })(document.querySelector('#compare input[type=search]'))");
        await ComesBack("compare");

        await app.Eval("document.querySelector('[data-view=settings]').click()");
        await app.Until("!document.querySelector('#settings').hidden");
        await ComesBack("settings");
    }

    private sealed class RunningApp : IAsyncDisposable
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };
        private readonly TempFolder _folder = new();
        private readonly int _port = FreePort();
        private ClientWebSocket? _socket;
        private int _id;
        private ProcessStartInfo _start = null!;

        public Process Process { get; private set; } = null!;
        public string Folder => _folder.Path;

        public static async Task<RunningApp> Open(AppSettings? settings = null, int sleepSeconds = 60)
        {
            var app = new RunningApp();
            if (settings is not null) new SettingsStore(Path.Combine(app.Folder, "config.json")).Update(_ => settings);
            // tests/HWBench.Tests/bin/<config>/<alvo> e src/HWBench.App/bin/<config>/<alvo> têm a mesma forma.
            var exe = Path.Combine(AppContext.BaseDirectory.Replace(Path.Combine("tests", "HWBench.Tests"), Path.Combine("src", "HWBench.App")), "HWBench.exe");
            var info = new ProcessStartInfo(exe, "--demo") { UseShellExecute = false };
            info.Environment["HWBENCH_DADOS"] = app.Folder;
            info.Environment["HWBENCH_PORTA"] = app._port.ToString();
            info.Environment["HWBENCH_DESCANSO"] = sleepSeconds.ToString();
            app._start = info;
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

        /// <summary>Abrir o programa de novo só traz a janela da cópia que já está aberta.</summary>
        public void Reveal() => Process.Start(_start)!.Dispose();

        /// <summary>Espera o navegador ser fechado com a janela escondida.</summary>
        public async Task UntilAsleep()
        {
            Disconnect();
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(30))
            {
                if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().All(e => e.Port != _port))
                {
                    Assert.False(Process.HasExited);
                    return;
                }
                await Task.Delay(200);
            }
            throw new TimeoutException("O navegador continuou aberto.\n" + Describe());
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
