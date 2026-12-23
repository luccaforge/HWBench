using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using HWBench.Core;

namespace HWBench.App;

public partial class App : Application
{
    private Mutex? _instance;
    private MonitorEngine? _engine;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var improved = e.Args.Contains("--demo-depois", StringComparer.OrdinalIgnoreCase);
        var demo = improved || e.Args.Contains("--demo", StringComparer.OrdinalIgnoreCase);

        // Duas cópias gravando ao mesmo tempo confundiriam a lista de registros.
        _instance = new Mutex(true, demo ? @"Local\HWBench_Demo" : @"Local\HWBench", out var first);
        if (!first)
        {
            ActivateOther();
            Shutdown();
            return;
        }

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HWBench");
        if (demo) root = Path.Combine(root, "demo");
        var store = new SessionStore(Path.Combine(root, "registros"));
        ISensorSource source = demo ? new DemoSource(improved) : new HwinfoReader();
        _engine = new MonitorEngine(source, store);

        MainWindow = new MainWindow(_engine, store, demo, Path.Combine(root, "webview"));
        MainWindow.Show(); // A leitura começa quando a interface fica pronta (Bridge, "init").
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _engine?.Dispose(); // Salva a gravação em andamento, se houver.
        _instance?.Dispose();
        base.OnExit(e);
    }

    private static void ActivateOther()
    {
        var handle = FindWindow(null, HWBench.App.MainWindow.WindowTitle);
        if (handle == 0) return;
        if (IsIconic(handle)) ShowWindow(handle, 9);
        SetForegroundWindow(handle);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string? cls, string title);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint handle);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint handle, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint handle);
}
