namespace HWBench.Core;

/// <summary>Tipos de leitura, na mesma ordem do enum SENSOR_READING_TYPE do HWiNFO.</summary>
public enum ReadingType { None, Temp, Volt, Fan, Current, Power, Clock, Usage, Other }

public enum HardwareKind { Gpu, Cpu, Memory, Drive, Network, Board, Other }

public sealed record SensorInfo
{
    /// <summary>Identificador estável entre execuções do HWiNFO.</summary>
    public required string Key { get; init; }
    public required string DeviceOrig { get; init; }
    public required string Device { get; init; }
    public required string LabelOrig { get; init; }
    public required string Label { get; init; }
    public required string Unit { get; init; }
    public ReadingType Type { get; init; }
    public HardwareKind Hardware { get; init; }
}

/// <summary>Leitura completa de todos os sensores em um instante.</summary>
public sealed record Snapshot(long PollTime, IReadOnlyList<SensorInfo> Sensors, IReadOnlyList<double?> Values);

public enum SourceState
{
    Connected,
    HwinfoNotRunning,
    SharedMemoryOff,
    /// <summary>A opção está salva no HWiNFO, mas ele ainda não começou a compartilhar os sensores.</summary>
    RestartNeeded,
    AccessDenied,
    Stale,
}

public sealed record ReadResult(SourceState State, Snapshot? Snapshot = null);

public interface ISensorSource
{
    ReadResult Read();
}

public sealed record SensorStats(double Min, double Avg, double Max, int Count);

/// <summary>Valor resumido de um sensor principal (temperatura da GPU etc.), usado na lista de registros.</summary>
/// <param name="Key">Chave do sensor; nula em registros feitos antes da versão 1.2.0.</param>
public sealed record Highlight(string Slot, string Label, string Unit, SensorStats Stats, string? Key = null);

public sealed record SessionMeta
{
    public int Version { get; init; } = 1;
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Note { get; init; } = "";
    /// <summary>Temperatura do ambiente em °C, digitada pelo usuário.</summary>
    public double? Ambient { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public double DurationSeconds { get; init; }
    public int SampleCount { get; init; }
    public int SensorCount { get; init; }
    public int Gaps { get; init; }
    public double GapSeconds { get; init; }
    /// <summary>Verdadeiro enquanto a gravação não foi encerrada normalmente.</summary>
    public bool Partial { get; init; }
    public IReadOnlyList<Highlight> Highlights { get; init; } = [];
    /// <summary>O que mais usou a GPU; nulo se nada se destacou ou se o registro é anterior a esta detecção.</summary>
    public Workload? Workload { get; init; }
}

public sealed record SensorSeries
{
    public required SensorInfo Info { get; init; }
    /// <summary>Um valor por instante de <see cref="SessionData.Times"/>; nulo quando não houve leitura.</summary>
    public required IReadOnlyList<double?> Values { get; init; }
    public SensorStats? Stats { get; init; }
}

public sealed record SessionData
{
    public required IReadOnlyList<double> Times { get; init; }
    public required IReadOnlyList<SensorSeries> Series { get; init; }
}

public sealed record Session(SessionMeta Meta, SessionData Data);
