using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace HWBench.App;

public partial class MainWindow : Window
{
    public const string WindowTitle = "HWBench";
    private const string Origin = "https://hwbench.local/";

    private readonly Bridge _bridge;
    private readonly string _browserData;
    private bool _quitting;

    /// <summary>Diz se fechar a janela deve só escondê-la.</summary>
    public Func<bool> HideOnClose { get; set; } = () => false;
    public event Action? Hidden;

    public MainWindow(Bridge bridge, bool demo, string browserData)
    {
        InitializeComponent();
        if (demo) Title = WindowTitle + " (demonstração)";
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        _browserData = browserData;
        _bridge = bridge;
        Loaded += async (_, _) => await OpenPage();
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
        if (e.Cancel || _quitting || Problem.IsVisible || !HideOnClose()) return;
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
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, _browserData);
            await Web.EnsureCoreWebView2Async(environment);
        }
        catch (Exception e)
        {
            Web.Visibility = Visibility.Collapsed;
            Problem.Text = "Não foi possível abrir a interface. O HWBench precisa do Microsoft Edge WebView2 Runtime, que já vem no Windows 11.\n\nDetalhe: " + e.Message;
            Problem.Visibility = Visibility.Visible;
            return;
        }

        var core = Web.CoreWebView2;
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
