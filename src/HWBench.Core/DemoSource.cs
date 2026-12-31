namespace HWBench.Core;

/// <summary>Carga simulada, para a demonstração não mostrar o que está aberto no PC.</summary>
public sealed class DemoWorkload : IWorkloadSource
{
    public IReadOnlyList<WorkloadSample> Read() => [new(new Workload("Teste simulado", WorkloadKind.StressTest, "demo"), 95)];
}

/// <summary>Sensores simulados, para conhecer o programa sem o HWiNFO.</summary>
public sealed class DemoSource(bool improved) : ISensorSource
{
    private readonly Random _random = new(improved ? 2 : 1);
    private readonly SensorInfo[] _sensors = BuildSensors();
    private readonly DateTime _start = DateTime.UtcNow;
    private long _lastSecond = -1;
    private Snapshot? _last;
    private double _gpu = 38, _cpu = 36;

    public ReadResult Read()
    {
        var elapsed = (DateTime.UtcNow - _start).TotalSeconds;
        var second = (long)elapsed;
        if (second != _lastSecond || _last is null)
        {
            _lastSecond = second;
            _last = new Snapshot(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), _sensors, Simulate(elapsed));
        }
        return new ReadResult(SourceState.Connected, _last);
    }

    private double?[] Simulate(double t)
    {
        double Noise(double amount) => (_random.NextDouble() - 0.5) * 2 * amount;
        var load = 0.9 + 0.08 * Math.Sin(t / 9) + Noise(0.02);
        _gpu += ((improved ? 61 : 69) * (0.4 + 0.6 * load) - _gpu) * 0.06;
        _cpu += ((improved ? 58 : 67) * (0.4 + 0.6 * load) - _cpu) * 0.09;
        var spot = _gpu + (improved ? 12 : 19) * load + Noise(0.6);
        var gpuPower = 158 * load + Noise(3);
        var cpuPower = 62 * load + Noise(2);
        return
        [
            Math.Round(_gpu, 1), Math.Round(spot, 1), Math.Round(_gpu + 9, 1), 100 * load, gpuPower, 900 + 14 * _gpu + Noise(15), 2650 + Noise(30), 0.98 + Noise(0.01), 5400 + Noise(40),
            Math.Round(_cpu, 1), Math.Round(_cpu + 2 + Noise(1), 1), Math.Round(100 - _cpu, 1), 62 * load, cpuPower, 4000 + Noise(60), 1.12 + Noise(0.01),
            1100 + 8 * _cpu + Noise(12), 34 + Noise(0.4), 41 + Noise(0.2), 11800 + 200 * load, 48 + Noise(0.3), 60 * load + Noise(20),
        ];
    }

    private static SensorInfo[] BuildSensors()
    {
        const string gpu = "GPU [#0]: Placa de vídeo simulada", cpu = "CPU [#0]: Processador simulado";
        const string board = "Placa-mãe simulada", drive = "Drive: SSD simulado", memory = "System: PC simulado";
        (string Device, string Label, string Unit, ReadingType Type)[] items =
        [
            (gpu, "GPU Temperature", "°C", ReadingType.Temp), (gpu, "GPU Hot Spot Temperature", "°C", ReadingType.Temp),
            (gpu, "GPU Memory Junction Temperature", "°C", ReadingType.Temp), (gpu, "GPU Utilization", "%", ReadingType.Usage),
            (gpu, "Total Board Power (TBP)", "W", ReadingType.Power), (gpu, "GPU Fan", "RPM", ReadingType.Fan),
            (gpu, "GPU Clock", "MHz", ReadingType.Clock), (gpu, "GPU Core Voltage (VDDCR_GFX)", "V", ReadingType.Volt),
            (gpu, "GPU Memory Usage", "MB", ReadingType.Other),
            (cpu, "CPU Package", "°C", ReadingType.Temp), (cpu, "Core Max", "°C", ReadingType.Temp),
            (cpu, "Core 0 Distance to TjMAX", "°C", ReadingType.Temp), (cpu, "Total CPU Usage", "%", ReadingType.Usage),
            (cpu, "CPU Package Power", "W", ReadingType.Power), (cpu, "Core Clocks (avg)", "MHz", ReadingType.Clock),
            (cpu, "Core 0 VID", "V", ReadingType.Volt),
            (board, "CPU", "RPM", ReadingType.Fan), (board, "Motherboard", "°C", ReadingType.Temp),
            (drive, "Drive Temperature", "°C", ReadingType.Temp), (memory, "Physical Memory Used", "MB", ReadingType.Other),
            (memory, "Physical Memory Load", "%", ReadingType.Other), (drive, "Read Rate", "MB/s", ReadingType.Other),
        ];
        return items.Select((x, i) => new SensorInfo
        {
            Key = $"DEMO:{i}:{x.Label}", DeviceOrig = x.Device, Device = x.Device, LabelOrig = x.Label, Label = x.Label,
            Unit = x.Unit, Type = x.Type, Hardware = HwinfoParser.Classify(x.Device),
        }).ToArray();
    }
}
