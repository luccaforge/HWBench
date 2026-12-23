namespace HWBench.Core;

/// <summary>Acumula mínimo, média e máximo sem guardar as amostras.</summary>
public sealed class StatsAccumulator
{
    private double _min = double.PositiveInfinity, _max = double.NegativeInfinity, _sum;
    private int _count;

    public void Add(double? value)
    {
        if (value is not { } v || !double.IsFinite(v)) return;
        if (v < _min) _min = v;
        if (v > _max) _max = v;
        _sum += v;
        _count++;
    }

    public SensorStats? Result => _count == 0 ? null : new SensorStats(_min, _sum / _count, _max, _count);

    public static SensorStats? Of(IEnumerable<double?> values)
    {
        var acc = new StatsAccumulator();
        foreach (var v in values) acc.Add(v);
        return acc.Result;
    }
}
