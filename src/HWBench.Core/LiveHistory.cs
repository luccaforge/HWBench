namespace HWBench.Core;

/// <summary>Leituras recentes, na ordem do catálogo de sensores.</summary>
public sealed record HistoryData(IReadOnlyList<long> Times, IReadOnlyList<IReadOnlyList<double?>> Values);

/// <summary>Guarda a última hora de leituras, para a interface poder ser refeita sem perder o gráfico. Não é seguro para uso concorrente.</summary>
public sealed class LiveHistory
{
    public const long WindowMs = 3_600_000;
    private const int DropBlock = 120; // descarta em blocos, para não deslocar as listas a cada leitura

    private readonly List<long> _times = [];
    private Dictionary<string, List<double>> _byKey = [];
    private List<double>[] _columns = [];

    /// <summary>Troca a lista de sensores. Os que continuam mantêm o que já foi lido.</summary>
    public void SetSensors(IReadOnlyList<SensorInfo> sensors)
    {
        var old = _byKey;
        _byKey = [];
        _columns = new List<double>[sensors.Count];
        for (var i = 0; i < sensors.Count; i++)
        {
            var key = sensors[i].Key;
            if (!_byKey.TryGetValue(key, out var column))
                _byKey[key] = column = old.GetValueOrDefault(key) ?? [.. Enumerable.Repeat(double.NaN, _times.Count)];
            _columns[i] = column;
        }
    }

    public void Add(long time, IReadOnlyList<double?> values)
    {
        _times.Add(time);
        for (var i = 0; i < _columns.Length; i++)
            if (_columns[i].Count < _times.Count) _columns[i].Add(values[i] ?? double.NaN); // NaN ocupa metade do espaço de um double?

        var drop = _times.FindIndex(t => t >= time - WindowMs);
        if (drop <= DropBlock) return;
        _times.RemoveRange(0, drop);
        foreach (var c in _byKey.Values) c.RemoveRange(0, drop);
    }

    /// <summary>Uma linha vazia interrompe o traço do gráfico.</summary>
    public void MarkGap(long time)
    {
        if (_times.Count == 0) return;
        _times.Add(time);
        foreach (var c in _byKey.Values) c.Add(double.NaN);
    }

    public HistoryData Copy() => new(_times.ToArray(),
        _columns.Select(c => (IReadOnlyList<double?>)c.Select(v => double.IsNaN(v) ? (double?)null : v).ToArray()).ToArray());
}
