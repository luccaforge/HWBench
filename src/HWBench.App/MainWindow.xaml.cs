using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace HWBench.App;

public partial class MainWindow : Window
{
    public const string WindowTitle = "HWBench";
    private const string Origin = "https://hwbench.local/";

    private readonly Bridge _bridge;
    private readonly string _browserData;
    private readonly Queue<DateTime> _failures = new();
    private readonly DispatcherTimer _sleepTimer = new();
    private WebView2? _web;
    private bool _quitting, _asleep;

    /// <summary>Diz se fechar a janela deve só escondê-la.</summary>
    public Func<bool> HideOnClose { get; set; } = () => false;
    /// <summary>Última etapa antes de sair. Falso cancela a saída.</summary>
    public Func<bool> ReadyToQuit { get; set; } = () => true;
    public event Action? Hidden;
    /// <summary>Porta por onde os testes controlam a interface. Nula no uso normal.</summary>
    public int? DebugPort { get; init; }
    /// <summary>Tempo escondida até fechar o navegador. Quem reabre logo não espera.</summary>
    public TimeSpan SleepAfter { get; init; } = TimeSpan.FromMinutes(1);

    public MainWindow(Bridge bridge, bool demo, string browserData)
    {
        InitializeComponent();
        if (demo) Title = WindowTitle + " (demonstração)";
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        _browserData = browserData;
        _bridge = bridge;
        Loaded += async (_, _) => await OpenPage();
        IsVisibleChanged += async (_, _) => await VisibilityChanged();
        _sleepTimer.Tick += async (_, _) => await Sleep();
    }

    private async Task VisibilityChanged()
    {
        _sleepTimer.Stop();
        if (IsVisible && _asleep)
        {
            _asleep = false;
            await OpenPage();
            return;
        }
        AdjustMemory();
        if (IsVisible || _quitting) return;
        _sleepTimer.Interval = SleepAfter;
        _sleepTimer.Start();
    }

    /// <summary>
    /// Escondida, a interface só gasta memória: fecha o navegador e o refaz quando a janela voltar.
    /// A leitura e a gravação não dependem dele. Se a página não puder ser refeita igual, tenta de novo depois.
    /// </summary>
    private async Task Sleep()
    {
        if (_web is not { CoreWebView2: { } core } web) return;
        string state;
        try { state = await core.ExecuteScriptAsync("window.pageState?.() ?? null"); }
        catch (Exception e) when (e is InvalidOperationException or COMException) { return; } // caiu; Recover cuida disso
        if (state == "null" || IsVisible || _quitting || web != _web) return;
        _sleepTimer.Stop();
        _asleep = true;
        _bridge.Detach(state);
        Discard();
    }

    /// <summary>Traz a janela de volta, esteja escondida, minimizada ou atrás de outra.</summary>
    public void Reveal()
    {
        if (_quitting) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void PrepareToQuit() => _quitting = true;

    public void Quit()
    {
        _quitting = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        // Com a interface quebrada, esconder só deixaria um programa inútil aberto.
        if (e.Cancel) return;
        if (_quitting || Problem.Visibility == Visibility.Visible || !HideOnClose())
        {
            if (ReadyToQuit()) return;
            e.Cancel = true;
            _quitting = false;
            Dispatcher.BeginInvoke(Reveal); // a janela só pode reaparecer depois que o fechamento for cancelado
            return;
        }
        e.Cancel = true;
        Hide();
        Hidden?.Invoke();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var dark = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
    }

    private async Task OpenPage()
    {
        var web = _web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(8, 8, 11) };
        try
        {
            Root.Children.Insert(0, web);
            var environment = await CoreWebView2Environment.CreateAsync(null, _browserData,
                new CoreWebView2EnvironmentOptions(DebugPort is { } port ? "--remote-debugging-port=" + port : null));
            await web.EnsureCoreWebView2Async(environment);
        }
        catch (Exception e)
        {
            Log.Write("Falha ao abrir a interface: " + e);
            ShowProblem("Não foi possível abrir a interface. O HWBench precisa do Microsoft Edge WebView2 Runtime, que já vem no Windows 11.\n\nDetalhe: " + e.Message);
            return;
        }

        var core = web.CoreWebView2;
        core.ProcessFailed += (_, e) =>
        {
            var kind = e.ProcessFailedKind;
            Log.Write($"Processo da interface falhou: {kind}, {e.Reason}, código {e.ExitCode}");
            Dispatcher.BeginInvoke(() => Recover(web, kind)); // o controle não pode ser refeito dentro do próprio evento
        };
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += Serve;
        // A interface é local: nada deve navegar para fora nem abrir janelas.
        core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Origin, StringComparison.Ordinal);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        _bridge.Attach(this, core);
        core.Navigate(Origin + "index.html");
        AdjustMemory();
    }

    /// <summary>Refaz a interface depois de uma queda. A gravação não depende dela e continua.</summary>
    private async void Recover(WebView2 web, CoreWebView2ProcessFailedKind kind)
    {
        var browser = kind == CoreWebView2ProcessFailedKind.BrowserProcessExited;
        if (web != _web || _quitting || !(browser || kind == CoreWebView2ProcessFailedKind.RenderProcessExited)) return;

        _failures.Enqueue(DateTime.UtcNow);
        while (DateTime.UtcNow - _failures.Peek() > TimeSpan.FromMinutes(1)) _failures.Dequeue();
        if (_failures.Count > 3)
        {
            ShowProblem("A interface parou de funcionar várias vezes seguidas. Se houver uma gravação em andamento, ela continua.\n\nFeche esta janela para salvar e encerrar, depois abra o HWBench de novo.");
            return;
        }
        if (!browser)
        {
            try { web.Reload(); return; }
            catch (InvalidOperationException) { /* o navegador também caiu: refaz tudo */ }
        }
        Discard();
        await OpenPage();
    }

    private void ShowProblem(string text)
    {
        Discard();
        Problem.Text = text;
        Problem.Visibility = Visibility.Visible;
    }

    private void Discard()
    {
        if (_web is not { } web) return;
        _web = null;
        Root.Children.Remove(web);
        web.Dispose();
    }

    /// <summary>Com a janela escondida, o navegador devolve a memória que puder.</summary>
    private void AdjustMemory()
    {
        try
        {
            if (_web?.CoreWebView2 is { } core)
                core.MemoryUsageTargetLevel = IsVisible ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low;
        }
        catch (InvalidOperationException) { /* o navegador caiu; Recover cuida disso */ }
    }

    private static void Serve(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var environment = ((CoreWebView2)sender!).Environment;
        var name = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
        var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("www/" + name);
        if (stream is null)
        {
            e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }
        var type = Path.GetExtension(name) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".svg" => "image/svg+xml",
            _ => "text/plain; charset=utf-8",
        };
        e.Response = environment.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}\nCache-Control: no-store");
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
