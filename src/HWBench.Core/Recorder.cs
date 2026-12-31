namespace HWBench.Core;

/// <summary>Acumula as amostras de uma gravação. Não é seguro para uso concorrente.</summary>
public sealed class Recorder(string id, string name, string note, double? ambient, DateTimeOffset startedAt)
{
    /// <summary>Intervalo entre amostras a partir do qual consideramos que houve perda de leitura.</summary>
    public const double GapThresholdSeconds = 15;

    private sealed class Column(SensorInfo info)
    {
        public SensorInfo Info = info;
        public readonly List<double?> Values = [];
        public readonly StatsAccumulator Stats = new();
    }

    private readonly List<double> _times = [];
    private readonly List<Column> _columns = [];
    private readonly Dictionary<string, Column> _byKey = [];
    private double? _lastSample;
    private bool _inGap;
    private int _gaps;
    private double _gapSeconds;

    public string Id => id;
    public int SampleCount { get; private set; }
    public int Gaps => _gaps;
    public WorkloadTracker Workloads { get; } = new();

    public void Add(double t, Snapshot snapshot)
    {
        if (_lastSample is { } last)
        {
            if (!_inGap && t - last > GapThresholdSeconds) MarkGap(last + 0.001);
            if (_inGap) _gapSeconds += t - last;
        }
        else if (t > GapThresholdSeconds)
        {
            // A leitura já estava fora do ar quando a gravação começou.
            _gaps++;
            _gapSeconds += t;
            _times.Add(0);
        }
        _inGap = false;
        _lastSample = t;

        var row = _times.Count;
        _times.Add(Math.Round(t, 3));
        for (var i = 0; i < snapshot.Sensors.Count; i++)
        {
            var info = snapshot.Sensors[i];
            if (!_byKey.TryGetValue(info.Key, out var column))
            {
                _byKey[info.Key] = column = new Column(info);
                _columns.Add(column);
            }
            while (column.Values.Count < row) column.Values.Add(null);
            double? value = snapshot.Values[i] is { } v ? Math.Round(v, 4) : null;
            column.Values.Add(value);
            column.Stats.Add(value);
        }
        SampleCount++;
    }

    /// <summary>Registra a perda de leitura: uma linha vazia interrompe o traço do gráfico.</summary>
    public void MarkGap(double t)
    {
        if (_inGap || _lastSample is null) return;
        _inGap = true;
        _gaps++;
        _times.Add(Math.Round(t, 3));
    }

    public Session Build(double duration, bool partial)
    {
        var series = new List<SensorSeries>(_columns.Count);
        foreach (var c in _columns)
        {
            while (c.Values.Count < _times.Count) c.Values.Add(null);
            series.Add(new SensorSeries { Info = c.Info, Values = c.Values.ToArray(), Stats = c.Stats.Result });
        }

        var gapSeconds = _gapSeconds + (_inGap && _lastSample is { } last ? Math.Max(0, duration - last) : 0);
        var meta = new SessionMeta
        {
            Id = id,
            Name = name,
            Note = note,
            Ambient = ambient,
            StartedAt = startedAt,
            DurationSeconds = Math.Round(duration, 1),
            SampleCount = SampleCount,
            SensorCount = series.Count,
            Gaps = _gaps,
            GapSeconds = Math.Round(gapSeconds, 1),
            Partial = partial,
            Highlights = BuildHighlights(series),
            Workload = Workloads.Main,
        };
        return new Session(meta, new SessionData { Times = _times.ToArray(), Series = series });
    }

    private static List<Highlight> BuildHighlights(List<SensorSeries> series)
    {
        var found = KeyMetrics.Find(series.Select(s => s.Info).ToList());
        var result = new List<Highlight>();
        foreach (var (slot, index) in found)
            if (series[index].Stats is { } stats)
                result.Add(new Highlight(slot, series[index].Info.Label, series[index].Info.Unit, stats, series[index].Info.Key));
        return result;
    }
}
