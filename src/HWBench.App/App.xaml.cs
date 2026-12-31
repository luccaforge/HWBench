using System.ComponentModel;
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
    private bool _restartAfterUpdate, _windowsClosing, _awake;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var improved = e.Args.Contains("--demo-depois", StringComparer.OrdinalIgnoreCase);
        var demo = improved || e.Args.Contains("--demo", StringComparer.OrdinalIgnoreCase);
        var name = demo ? "HWBench_Demo" : "HWBench";
        // Os testes da interface usam outra pasta, para não tocar nos dados nem na cópia aberta do usuário.
        var testFolder = demo ? Environment.GetEnvironmentVariable("HWBENCH_DADOS") : null;
        if (testFolder is not null) name += "_" + Path.GetFileName(testFolder);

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
        if (demo) root = testFolder ?? Path.Combine(root, "demo");
        Log.Open(Path.Combine(root, "erros.log"));
        AppDomain.CurrentDomain.UnhandledException += (_, x) =>
        {
            Log.Write("O programa foi encerrado por um erro: " + x.ExceptionObject);
            _engine?.Dispose(); // última chance de salvar a gravação
        };
        _settings = new SettingsStore(Path.Combine(root, "config.json"));
        var store = new SessionStore(Path.Combine(root, "registros"));
        ISensorSource source = demo ? new DemoSource(improved) : new HwinfoReader();
        _engine = new MonitorEngine(source, store, demo ? new DemoWorkload() : new GpuWorkloadSource());
        _engine.Failed += Log.Write;
        _engine.Cycled += KeepAwake;

        // Uma cópia avulsa não tem o que atualizar: o instalador criaria outra em vez de trocar esta.
        if (!demo && File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"))) _updater = CreateUpdater(Path.Combine(root, "atualizacao"));

        var bridge = new Bridge(_engine, store, demo, _settings, _updater);
        var window = new MainWindow(bridge, demo, Path.Combine(root, "webview"))
        {
            // Como administrador, o WebView2 ignora a variável de ambiente dele, então a porta passa por aqui.
            DebugPort = testFolder is not null && int.TryParse(Environment.GetEnvironmentVariable("HWBENCH_PORTA"), out var port) ? port : null,
            SleepAfter = testFolder is not null && int.TryParse(Environment.GetEnvironmentVariable("HWBENCH_DESCANSO"), out var rest) ? TimeSpan.FromSeconds(rest) : TimeSpan.FromMinutes(1),
        };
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
        window.ReadyToQuit = SaveBeforeQuit;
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write(e.ToString()); }
    }

    private void NotifyIfHidden(string title, string text) => Dispatcher.BeginInvoke(() =>
    {
        if (MainWindow is { IsVisible: false }) _tray?.Notify(title, text);
    });

    /// <summary>Salva a gravação antes de sair. Devolve falso se o usuário preferir continuar no programa.</summary>
    private bool SaveBeforeQuit()
    {
        while (_engine!.Current.Recording is not null)
        {
            try { _engine.StopRecording(); }
            catch (Exception e)
            {
                if (_engine.Current.Recording is null) break; // não houve nenhuma leitura, então não há o que salvar
                Log.Write("Falha ao salvar na saída: " + e);
                if (_windowsClosing) break;
                var answer = MessageBox.Show($"Não foi possível salvar a gravação em andamento.\n\n{ErrorText.Of(e)}\n\n" +
                    "Sim: tentar salvar de novo.\nNão: sair e perder o que ainda não foi salvo.\nCancelar: continuar no HWBench.",
                    "HWBench", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Yes);
                if (answer == MessageBoxResult.No) break;
                if (answer == MessageBoxResult.Yes) continue;
                _restartAfterUpdate = false;
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Impede o PC de dormir no meio de uma gravação; a tela ainda pode apagar.
    /// O Windows liga este pedido à thread que o fez, e por isso ele vem sempre do motor.
    /// </summary>
    private void KeepAwake(bool recording)
    {
        const uint continuous = 0x80000000, systemRequired = 1;
        if (recording == _awake) return;
        _awake = recording;
        _ = SetThreadExecutionState(recording ? continuous | systemRequired : continuous);
    }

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
        if (_updater?.InstallerPath is not { } setup) return;
        if (!_restartAfterUpdate && !_settings!.Current.AutoUpdate) return;
        // O arquivo pode ter sido baixado há dias. Fica aberto até o instalador começar, para ninguém trocá-lo.
        using var verified = _updater.OpenVerifiedInstaller();
        if (verified is null) { Log.Write("O instalador baixado sumiu ou mudou, então não foi executado."); return; }
        // Sem fechar programas: se o HWBench for reaberto nesse instante, a atualização é que desiste.
        var arguments = "/NORESTART /NOCLOSEAPPLICATIONS " + (_restartAfterUpdate ? "/SILENT /REABRIR=1" : "/VERYSILENT /SUPPRESSMSGBOXES");
        try { Process.Start(new ProcessStartInfo(setup, arguments) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is Win32Exception or IOException) { Log.Write(e.ToString()); } // tenta de novo na próxima vez
    }

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
}
