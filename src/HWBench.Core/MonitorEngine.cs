using System.Diagnostics;

namespace HWBench.Core;

public sealed record LiveCatalog(IReadOnlyList<SensorInfo> Sensors, IReadOnlyDictionary<string, int> Metrics);

public sealed record RecordingState(string Id, string Name, double Elapsed, double? Limit, int Samples, int Gaps, Workload? Workload);

public sealed record LiveTick(long Time, IReadOnlyList<double?> Values, IReadOnlyList<SensorStats?> Stats, RecordingState? Recording);

/// <summary>Tudo de que a interface precisa para continuar de onde parou.</summary>
public sealed record LiveView(SourceState? State, LiveCatalog? Catalog, RecordingState? Recording, HistoryData History, LiveTick? Last);

public sealed record RecordingRequest(string Name, string Note, double? Ambient, double? LimitSeconds);

/// <summary>
/// Consulta a fonte de sensores em segundo plano, mantém as estatísticas ao vivo e conduz a gravação.
/// Os eventos são disparados na thread do motor.
/// </summary>
public sealed class MonitorEngine(ISensorSource source, SessionStore store, IWorkloadSource? workloads = null) : IDisposable
{
    private const double StaleAfterSeconds = 15;
    private const double WorkloadIntervalSeconds = 5;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Thread? _thread;

    private SourceState? _state;
    private long? _lastPoll;
    private IReadOnlyList<double?> _lastValues = [];
    private double _lastChange;
    private IReadOnlyList<SensorInfo> _sensors = [];
    private StatsAccumulator[] _stats = [];
    private LiveCatalog? _catalog;
    private readonly LiveHistory _history = new();
    private LiveTick? _lastTick;

    private Recorder? _recorder;
    private RecordingRequest? _request;
    private double _recordStart, _nextPartialSave, _nextWorkload;

    public event Action<SourceState>? StateChanged;
    public event Action<LiveCatalog>? CatalogChanged;
    public event Action<LiveTick>? Ticked;
    public event Action<RecordingState?>? RecordingChanged;
    /// <summary>Gravação encerrada pelo tempo escolhido.</summary>
    public event Action<SessionMeta>? AutoStopped;
    public event Action<string>? Failed;
    /// <summary>Fim de cada ciclo, sempre na mesma thread, dizendo se há gravação em andamento.</summary>
    public event Action<bool>? Cycled;

    /// <summary>Inicia a leitura em segundo plano. Chamadas repetidas não têm efeito.</summary>
    public void Start()
    {
        if (_thread is not null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "HWBench sensores" };
        _thread.Start();
    }

    public (SourceState? State, LiveCatalog? Catalog, RecordingState? Recording) Current
    {
        get { lock (_gate) return (_state, _catalog, Describe(Now)); }
    }

    public LiveView View
    {
        get { lock (_gate) return new LiveView(_state, _catalog, Describe(Now), _history.Copy(), _lastTick); }
    }

    private double Now => _clock.Elapsed.TotalSeconds;

    private void Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                Step(Now);
                Cycled?.Invoke(Current.Recording is not null);
            }
            catch (Exception e) { Failed?.Invoke("Falha ao ler os sensores: " + ErrorText.Of(e)); }
            _stop.Token.WaitHandle.WaitOne(Interval);
        }
    }

    public RecordingState StartRecording(RecordingRequest request) => StartRecording(request, Now);

    public RecordingState StartRecording(RecordingRequest request, double now)
    {
        lock (_gate)
        {
            if (_recorder is not null) throw new InvalidOperationException("Já existe uma gravação em andamento.");
            if (_state != SourceState.Connected) throw new InvalidOperationException("Os sensores do HWiNFO não estão disponíveis agora.");
            var started = DateTimeOffset.Now;
            _recorder = new Recorder(SessionStore.NewId(started), request.Name, request.Note, request.Ambient, started);
            _request = request;
            _recordStart = now;
            _nextPartialSave = now + 60;
            _nextWorkload = now;
            ResetStats();
            return Describe(now)!;
        }
    }

    public SessionMeta StopRecording() => StopRecording(Now);

    public SessionMeta StopRecording(double now)
    {
        lock (_gate)
        {
            if (_recorder is null) throw new InvalidOperationException("Não há gravação em andamento.");
            if (_recorder.SampleCount == 0)
            {
                _recorder = null;
                ResetStats();
                throw new InvalidOperationException("A gravação foi encerrada antes da primeira leitura, então nada foi salvo.");
            }
            var session = _recorder.Build(now - _recordStart, partial: false);
            store.Save(session); // Se falhar, a gravação continua ativa e o usuário pode tentar de novo.
            _recorder = null;
            ResetStats();
            return session.Meta;
        }
    }

    /// <summary>Um ciclo de leitura. Público para que os testes controlem o tempo.</summary>
    public void Step(double now)
    {
        var read = source.Read();
        var events = new List<Action>();
        lock (_gate)
        {
            var state = read.State;
            Snapshot? fresh = null;
            if (state == SourceState.Connected && read.Snapshot is { } snap)
            {
                // O horário do HWiNFO só tem segundos: em leituras mais rápidas, só os valores mudam.
                if (snap.PollTime != _lastPoll || !snap.Values.SequenceEqual(_lastValues))
                {
                    // A primeira leitura depois de abrir ou reconectar pode ser antiga, mas a próxima já a corrige.
                    _lastPoll = snap.PollTime;
                    _lastValues = snap.Values;
                    _lastChange = now;
                    fresh = snap;
                }
                else if (now - _lastChange > StaleAfterSeconds) state = SourceState.Stale;
            }

            if (state != _state)
            {
                if (_state == SourceState.Connected) _history.MarkGap(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                _state = state;
                events.Add(() => StateChanged?.Invoke(state));
            }

            if (state != SourceState.Connected) _recorder?.MarkGap(now - _recordStart);
            else if (fresh is not null) Accept(fresh, now, events);

            if (_recorder is not null)
            {
                if (_request!.LimitSeconds is { } limit && now - _recordStart >= limit) AutoStop(now, events);
                else
                {
                    if (now >= _nextPartialSave) SavePartial(now, events);
                    var recording = Describe(now);
                    events.Add(() => RecordingChanged?.Invoke(recording));
                }
            }
        }
        foreach (var e in events) e();
        DetectWorkload(now);
    }

    /// <summary>Só durante a gravação, e fora da trava: descobrir o nome de um jogo pode ler o disco.</summary>
    private void DetectWorkload(double now)
    {
        Recorder? recorder;
        lock (_gate)
        {
            recorder = _recorder;
            if (workloads is null || recorder is null || now < _nextWorkload) return;
            _nextWorkload = now + WorkloadIntervalSeconds;
        }
        if (workloads.Read() is not { } samples) return;
        lock (_gate) recorder.Workloads.Add(samples);
    }

    private void Accept(Snapshot snap, double now, List<Action> events)
    {
        if (!SameSensors(snap.Sensors))
        {
            var old = new Dictionary<string, StatsAccumulator>();
            for (var i = 0; i < _sensors.Count; i++) old[_sensors[i].Key] = _stats[i];
            _sensors = snap.Sensors;
            _stats = _sensors.Select(s => old.GetValueOrDefault(s.Key) ?? new StatsAccumulator()).ToArray();
            _history.SetSensors(_sensors);
            var catalog = _catalog = new LiveCatalog(_sensors, KeyMetrics.Find(_sensors));
            events.Add(() => CatalogChanged?.Invoke(catalog));
        }

        for (var i = 0; i < _stats.Length; i++) _stats[i].Add(snap.Values[i]);
        _recorder?.Add(now - _recordStart, snap);
        var tick = new LiveTick(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), snap.Values,
            _stats.Select(s => s.Result).ToArray(), Describe(now));
        _lastTick = tick;
        _history.Add(tick.Time, tick.Values);
        events.Add(() => Ticked?.Invoke(tick));
    }

    private void AutoStop(double now, List<Action> events)
    {
        try
        {
            var meta = StopRecording(now);
            events.Add(() => AutoStopped?.Invoke(meta));
        }
        catch (Exception e)
        {
            // Sem o limite, a gravação segue e o botão Parar permite tentar salvar de novo.
            _request = _request! with { LimitSeconds = null };
            events.Add(() => Failed?.Invoke("O tempo terminou, mas não foi possível salvar: " + ErrorText.Of(e)));
        }
        events.Add(() => RecordingChanged?.Invoke(Current.Recording));
    }

    private void SavePartial(double now, List<Action> events)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            if (_recorder!.SampleCount > 0) store.Save(_recorder.Build(now - _recordStart, partial: true));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            events.Add(() => Failed?.Invoke("Não foi possível salvar a cópia de segurança da gravação: " + ErrorText.Of(e)));
        }
        // Gravações de muitas horas demoram mais para salvar; o intervalo cresce junto.
        _nextPartialSave = now + Math.Max(60, watch.Elapsed.TotalSeconds * 50);
    }

    private bool SameSensors(IReadOnlyList<SensorInfo> sensors)
    {
        if (sensors.Count != _sensors.Count) return false;
        for (var i = 0; i < sensors.Count; i++)
            if (sensors[i] != _sensors[i]) return false;
        return true;
    }

    private void ResetStats() => _stats = _sensors.Select(_ => new StatsAccumulator()).ToArray();

    private RecordingState? Describe(double now) => _recorder is null ? null
        : new RecordingState(_recorder.Id, _request!.Name, now - _recordStart, _request.LimitSeconds, _recorder.SampleCount, _recorder.Gaps, _recorder.Workloads.Main);

    /// <summary>Encerra o motor. Uma gravação em andamento é salva.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        _thread?.Join(3000);
        lock (_gate)
        {
            if (_recorder is not null)
            {
                try { StopRecording(); }
                catch (Exception e) { Failed?.Invoke("Não foi possível salvar a gravação ao sair: " + ErrorText.Of(e)); }
            }
        }
    }
}
