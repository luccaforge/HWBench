using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using HWBench.Core;

namespace HWBench.App;

public partial class App : Application
{
    private Mutex? _instance;
    private EventWaitHandle? _openRequest;
    private MonitorEngine? _engine;
    private SettingsStore? _settings;
    private Updater? _updater;
    private TrayIcon? _tray;
    private DispatcherTimer? _updateTimer;
    private bool _restartAfterUpdate, _windowsClosing;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var improved = e.Args.Contains("--demo-depois", StringComparer.OrdinalIgnoreCase);
        var demo = improved || e.Args.Contains("--demo", StringComparer.OrdinalIgnoreCase);
        var name = demo ? "HWBench_Demo" : "HWBench";

        // Duas cópias gravando ao mesmo tempo confundiriam a lista de registros.
        _instance = new Mutex(true, @"Local\" + name, out var first);
        _openRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + name + "_Abrir");
        if (!first)
        {
            AllowSetForegroundWindow(-1); // a outra cópia só pode vir para a frente com esta permissão
            _openRequest.Set();
            Shutdown();
            return;
        }

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HWBench");
        if (demo) root = Path.Combine(root, "demo");
        _settings = new SettingsStore(Path.Combine(root, "config.json"));
        var store = new SessionStore(Path.Combine(root, "registros"));
        ISensorSource source = demo ? new DemoSource(improved) : new HwinfoReader();
        _engine = new MonitorEngine(source, store);

        // Uma cópia avulsa não tem o que atualizar: o instalador criaria outra em vez de trocar esta.
        if (!demo && File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"))) _updater = CreateUpdater(Path.Combine(root, "atualizacao"));

        var bridge = new Bridge(_engine, store, demo, _settings, _updater);
        var window = new MainWindow(bridge, demo, Path.Combine(root, "webview"));
        MainWindow = window;
        _tray = new TrayIcon(window.Title, window.Reveal, window.Quit) { Visible = _settings.Current.KeepInBackground };
        bridge.SettingsChanged += s =>
        {
            _tray.Visible = s.KeepInBackground;
            if (s.AutoUpdate) _ = _updater?.CheckAsync();
        };
        bridge.RestartRequested += () => { _restartAfterUpdate = true; window.Quit(); };
        window.HideOnClose = () => _settings.Current.KeepInBackground;
        window.Hidden += ExplainBackground;
        _engine.AutoStopped += m => NotifyIfHidden("Gravação concluída", "Registro salvo: " + m.Name);
        SessionEnding += (_, _) => { _windowsClosing = true; window.PrepareToQuit(); };
        ThreadPool.RegisterWaitForSingleObject(_openRequest, (_, _) => Dispatcher.BeginInvoke(window.Reveal), null, Timeout.Infinite, executeOnlyOnce: false);

        window.Show(); // A leitura começa quando a interface fica pronta (Bridge, "init").
        StartUpdates();
    }

    private static Updater CreateUpdater(string folder)
    {
        var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("HWBench/" + Bridge.AppVersion.ToString(3)); // o GitHub exige
        return new Updater(http, Bridge.AppVersion, folder);
    }

    private void StartUpdates()
    {
        if (_updater is null) return;
        _updater.Changed += s =>
        {
            if (s.Phase == UpdatePhase.Ready) NotifyIfHidden("Atualização pronta", $"O HWBench {s.Version} será instalado quando você sair do programa.");
        };
        void Check() { if (_settings!.Current.AutoUpdate) _ = _updater.CheckAsync(); }
        // Em segundo plano o programa pode passar dias aberto.
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        _updateTimer.Tick += (_, _) => Check();
        _updateTimer.Start();
        Check();
    }

    private void ExplainBackground()
    {
        if (_settings!.Current.BackgroundHintShown) return;
        _tray!.Notify("O HWBench continua aberto", "Clique neste ícone para voltar. Para encerrar, clique com o botão direito e escolha Sair.");
        try { _settings.Update(s => s with { BackgroundHintShown = true }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Debug.WriteLine(e); }
    }

    private void NotifyIfHidden(string title, string text) => Dispatcher.BeginInvoke(() =>
    {
        if (MainWindow is { IsVisible: false }) _tray?.Notify(title, text);
    });

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _engine?.Dispose(); // Salva a gravação em andamento, se houver.
        _instance?.Dispose(); // O instalador só começa com o programa fechado.
        if (!_windowsClosing) InstallUpdate();
        base.OnExit(e);
    }

    private void InstallUpdate()
    {
        if (_updater?.InstallerPath is not { } setup || !File.Exists(setup)) return;
        if (!_restartAfterUpdate && !_settings!.Current.AutoUpdate) return;
        // Sem fechar programas: se o HWBench for reaberto nesse instante, a atualização é que desiste.
        var arguments = "/NORESTART /NOCLOSEAPPLICATIONS " + (_restartAfterUpdate ? "/SILENT /REABRIR=1" : "/VERYSILENT /SUPPRESSMSGBOXES");
        try { Process.Start(new ProcessStartInfo(setup, arguments) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { Debug.WriteLine(e); } // tenta de novo na próxima vez
    }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
}
