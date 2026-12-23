namespace HWBench.Core;

/// <summary>Localiza os sensores principais de GPU e CPU pelos nomes originais do HWiNFO.</summary>
public static class KeyMetrics
{
    private sealed record Rule(string Slot, HardwareKind Hardware, ReadingType Type, string[] Names, bool AnyFallback = false);

    // Os nomes vão do mais para o menos específico (AMD, NVIDIA e Intel usam rótulos diferentes).
    private static readonly Rule[] Rules =
    [
        new("gpuTemp", HardwareKind.Gpu, ReadingType.Temp, ["GPU Temperature", "GPU Edge Temperature"], AnyFallback: true),
        new("gpuHotspot", HardwareKind.Gpu, ReadingType.Temp, ["GPU Hot Spot Temperature", "GPU Hotspot Temperature", "GPU Hot Spot", "GPU GCD Hotspot", "GPU GCD Hotspot Temperature"]),
        new("gpuMemTemp", HardwareKind.Gpu, ReadingType.Temp, ["GPU Memory Junction Temperature", "GPU Memory Temperature", "GPU Memory A0/A1 Temperature"]),
        new("gpuUsage", HardwareKind.Gpu, ReadingType.Usage, ["GPU Utilization", "GPU Core Load", "GPU D3D Usage"]),
        new("gpuPower", HardwareKind.Gpu, ReadingType.Power, ["Total Board Power (TBP)", "Total Board Power", "GPU Power", "GPU ASIC Power", "Total Graphics Power (TGP)", "GPU Power (Total)", "GPU PPT"]),
        new("gpuFan", HardwareKind.Gpu, ReadingType.Fan, ["GPU Fan", "GPU Fan1", "GPU Fan 1"], AnyFallback: true),
        new("gpuClock", HardwareKind.Gpu, ReadingType.Clock, ["GPU Clock", "GPU Front End Clock", "GPU Shader Clock"]),
        new("cpuTemp", HardwareKind.Cpu, ReadingType.Temp, ["CPU Package", "CPU (Tctl/Tdie)", "CPU Die (average)", "Core Max", "CPU Entire Package"], AnyFallback: true),
        new("cpuUsage", HardwareKind.Cpu, ReadingType.Usage, ["Total CPU Usage", "Max CPU/Thread Usage"]),
        new("cpuPower", HardwareKind.Cpu, ReadingType.Power, ["CPU Package Power", "CPU PPT"]),
        new("cpuClock", HardwareKind.Cpu, ReadingType.Clock, ["Core Clocks (avg)", "Average Effective Clock", "Core Effective Clocks (avg)", "P-core 0 Clock", "Core 0 Clock"]),
    ];

    public static IReadOnlyDictionary<string, int> Find(IReadOnlyList<SensorInfo> sensors)
    {
        var result = new Dictionary<string, int>();
        foreach (var rule in Rules)
        {
            var best = -1;
            foreach (var name in rule.Names)
            {
                best = IndexOf(sensors, s => s.Hardware == rule.Hardware && s.Type == rule.Type
                    && s.LabelOrig.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (best >= 0) break;
            }
            if (best >= 0) result[rule.Slot] = best;
        }

        // Sem o nome esperado, usa o primeiro sensor do tipo que ainda não tenha outro papel.
        foreach (var rule in Rules.Where(r => r.AnyFallback && !result.ContainsKey(r.Slot)))
        {
            var used = result.Values.ToHashSet();
            var index = Enumerable.Range(0, sensors.Count).FirstOrDefault(i => !used.Contains(i)
                && sensors[i].Hardware == rule.Hardware && sensors[i].Type == rule.Type
                && TempRoles.Of(sensors[i]) is (TempRole.None or TempRole.Normal), -1);
            if (index >= 0) result[rule.Slot] = index;
        }

        // A ventoinha da CPU aparece no chip da placa-mãe, não no dispositivo "CPU".
        var cpuFan = IndexOf(sensors, s => s.Type == ReadingType.Fan && s.Hardware != HardwareKind.Gpu
            && s.LabelOrig.StartsWith("CPU", StringComparison.OrdinalIgnoreCase));
        if (cpuFan >= 0) result["cpuFan"] = cpuFan;
        return result;
    }

    private static int IndexOf(IReadOnlyList<SensorInfo> sensors, Func<SensorInfo, bool> match)
    {
        for (var i = 0; i < sensors.Count; i++)
            if (match(sensors[i])) return i;
        return -1;
    }
}

public enum TempRole
{
    /// <summary>Não é temperatura.</summary>
    None,
    /// <summary>Temperatura comum: menor é melhor.</summary>
    Normal,
    /// <summary>Distância até o limite (TjMAX): maior é melhor.</summary>
    Distance,
    /// <summary>Diferença entre dois sensores: menor é melhor, e o ambiente não a altera.</summary>
    Delta,
    /// <summary>Limite configurado: não mede nada, então não é melhor nem pior.</summary>
    Limit,
}

public static class TempRoles
{
    public static TempRole Of(SensorInfo s)
    {
        if (s.Type != ReadingType.Temp) return TempRole.None;
        if (s.LabelOrig.Contains("Distance to TjMAX", StringComparison.OrdinalIgnoreCase)) return TempRole.Distance;
        if (s.LabelOrig.Contains("Delta", StringComparison.OrdinalIgnoreCase)) return TempRole.Delta;
        if (s.LabelOrig.Contains("Limit", StringComparison.OrdinalIgnoreCase)) return TempRole.Limit;
        return TempRole.Normal;
    }
}
