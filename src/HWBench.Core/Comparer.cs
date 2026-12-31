using System.Globalization;

namespace HWBench.Core;

public enum Verdict { Neutral, Better, Worse, Same }

public sealed record Delta(double Min, double Avg, double Max);

public sealed record ComparisonRow
{
    /// <summary>Chave do sensor no registro "agora".</summary>
    public required string Key { get; init; }
    public required string KeyBefore { get; init; }
    public required SensorInfo Info { get; init; }
    public required SensorStats Before { get; init; }
    public required SensorStats After { get; init; }
    public required Delta Delta { get; init; }
    /// <summary>Diferença já descontando a mudança do ambiente; só para temperaturas.</summary>
    public Delta? Adjusted { get; init; }
    public Verdict Verdict { get; init; }
    public string? Slot { get; init; }
}

public sealed record Notice(string Level, string Text);

public sealed record Comparison
{
    public required SessionMeta Before { get; init; }
    public required SessionMeta After { get; init; }
    public required IReadOnlyList<ComparisonRow> Rows { get; init; }
    public required IReadOnlyList<SensorInfo> OnlyBefore { get; init; }
    public required IReadOnlyList<SensorInfo> OnlyAfter { get; init; }
    public required IReadOnlyList<Notice> Notices { get; init; }
}

public static class Comparer
{
    /// <summary>Diferenças menores que isto (°C) contam como "sem mudança": os sensores têm resolução de até 1 °C.</summary>
    public const double SameThreshold = 0.5;

    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    public static Comparison Compare(Session before, Session after)
    {
        var pairs = Match(before.Data.Series, after.Data.Series);
        var slots = KeyMetrics.Find(after.Data.Series.Select(s => s.Info).ToList())
            .ToDictionary(p => after.Data.Series[p.Value].Info.Key, p => p.Key);
        double? ambientShift = before.Meta.Ambient is { } a && after.Meta.Ambient is { } b ? b - a : null;

        var rows = new List<ComparisonRow>();
        foreach (var (old, now) in pairs)
        {
            if (old.Stats is not { } x || now.Stats is not { } y) continue;
            var delta = new Delta(y.Min - x.Min, y.Avg - x.Avg, y.Max - x.Max);
            var role = TempRoles.Of(now.Info);
            Delta? adjusted = null;
            if (ambientShift is { } shift && role is (TempRole.Normal or TempRole.Distance))
            {
                // Quarto mais quente sobe a temperatura e reduz a distância até o limite.
                var s = (role == TempRole.Normal ? -shift : shift) * DegreeSize(now.Info);
                adjusted = new Delta(delta.Min + s, delta.Avg + s, delta.Max + s);
            }
            rows.Add(new ComparisonRow
            {
                Key = now.Info.Key,
                KeyBefore = old.Info.Key,
                Info = now.Info,
                Before = x,
                After = y,
                Delta = delta,
                Adjusted = adjusted,
                Verdict = Judge(role, (adjusted ?? delta).Avg / DegreeSize(now.Info)),
                Slot = slots.GetValueOrDefault(now.Info.Key),
            });
        }

        var oldMatched = pairs.Select(p => p.Old.Info.Key).ToHashSet();
        var newMatched = pairs.Select(p => p.Now.Info.Key).ToHashSet();
        return new Comparison
        {
            Before = before.Meta,
            After = after.Meta,
            Rows = rows,
            OnlyBefore = before.Data.Series.Select(s => s.Info).Where(i => !oldMatched.Contains(i.Key)).ToList(),
            OnlyAfter = after.Data.Series.Select(s => s.Info).Where(i => !newMatched.Contains(i.Key)).ToList(),
            Notices = BuildNotices(before.Meta, after.Meta, rows),
        };
    }

    /// <summary>O ambiente e o limite estão em °C, mas o HWiNFO pode mostrar os sensores em °F.</summary>
    private static double DegreeSize(SensorInfo s) => s.Unit.Contains('F') ? 1.8 : 1;

    private static Verdict Judge(TempRole role, double delta)
    {
        if (role is TempRole.None or TempRole.Limit) return Verdict.Neutral;
        if (Math.Abs(delta) < SameThreshold) return Verdict.Same;
        return delta < 0 == (role != TempRole.Distance) ? Verdict.Better : Verdict.Worse;
    }

    private static List<(SensorSeries Old, SensorSeries Now)> Match(IReadOnlyList<SensorSeries> before, IReadOnlyList<SensorSeries> after)
    {
        var pairs = new List<(SensorSeries, SensorSeries)>();
        var byKey = before.ToDictionary(s => s.Info.Key);
        var used = new HashSet<string>();
        var pending = new List<SensorSeries>();
        foreach (var now in after)
        {
            if (byKey.TryGetValue(now.Info.Key, out var old) && old.Info.Unit == now.Info.Unit)
            {
                pairs.Add((old, now));
                used.Add(old.Info.Key);
            }
            else pending.Add(now);
        }

        // Reinstalar a peça ou o driver pode mudar o número da instância: tenta pelo nome, se for único.
        static (string, string, string) NameOf(SensorSeries s) => (s.Info.DeviceOrig, s.Info.LabelOrig, s.Info.Unit);
        var oldByName = before.Where(s => !used.Contains(s.Info.Key)).ToLookup(NameOf);
        foreach (var group in pending.GroupBy(NameOf))
        {
            var candidates = oldByName[group.Key].ToList();
            if (candidates.Count == 1 && group.Count() == 1) pairs.Add((candidates[0], group.First()));
        }
        return pairs;
    }

    private static List<Notice> BuildNotices(SessionMeta before, SessionMeta after, List<ComparisonRow> rows)
    {
        var notices = new List<Notice>();
        var bySlot = rows.Where(r => r.Slot is not null).ToDictionary(r => r.Slot!);

        if (before.Workload is { } old && after.Workload is { } now && !old.SameAs(now))
            notices.Add(new("warning", $"Os registros são de cargas diferentes: {old.Name} antes e {now.Name} agora. Para uma comparação justa, repita o mesmo jogo ou teste."));

        foreach (var (slot, part) in new[] { ("gpuPower", "GPU"), ("cpuPower", "CPU") })
        {
            if (!bySlot.TryGetValue(slot, out var r) || r.Before.Avg <= 0) continue;
            var change = r.Delta.Avg / r.Before.Avg;
            if (Math.Abs(change) > 0.10)
                notices.Add(new("warning", $"O consumo médio da {part} mudou {Signed(change * 100, 0)}% ({N(r.Before.Avg, 0)} → {N(r.After.Avg, 0)} {r.Info.Unit}). Com carga diferente, parte da diferença de temperatura não vem da manutenção."));
        }
        foreach (var (slot, part) in new[] { ("gpuUsage", "GPU"), ("cpuUsage", "CPU") })
        {
            if (bySlot.TryGetValue(slot, out var r) && Math.Abs(r.Delta.Avg) > 10)
                notices.Add(new("warning", $"O uso médio da {part} foi de {N(r.Before.Avg, 0)}% para {N(r.After.Avg, 0)}%. Para uma comparação justa, repita o mesmo jogo ou teste."));
        }
        foreach (var (slot, part) in new[] { ("gpuFan", "GPU"), ("cpuFan", "CPU") })
        {
            if (bySlot.TryGetValue(slot, out var r) && r.Before.Avg > 0 && Math.Abs(r.Delta.Avg / r.Before.Avg) > 0.10)
                notices.Add(new("info", $"A ventoinha da {part} girou {(r.Delta.Avg > 0 ? "mais rápido" : "mais devagar")} ({N(r.Before.Avg, 0)} → {N(r.After.Avg, 0)} {r.Info.Unit}), o que também mexe na temperatura."));
        }

        var shorter = Math.Min(before.DurationSeconds, after.DurationSeconds);
        var longer = Math.Max(before.DurationSeconds, after.DurationSeconds);
        if (longer - shorter > 30 && longer > shorter * 1.25)
            notices.Add(new("warning", $"As durações são bem diferentes ({Clock(before.DurationSeconds)} e {Clock(after.DurationSeconds)}). A média do registro mais curto pesa mais o período de aquecimento."));

        if (before.Ambient is null || after.Ambient is null)
        {
            var missing = before.Ambient is null && after.Ambient is null ? "nos dois registros"
                : before.Ambient is null ? "no registro de antes" : "no registro de agora";
            notices.Add(new("info", $"Falta a temperatura ambiente {missing}. Preencha para ver a diferença descontando o ambiente."));
        }

        foreach (var (meta, which) in new[] { (before, "de antes"), (after, "de agora") })
            if (meta.Gaps > 0)
                notices.Add(new("info", $"O registro {which} ficou {Clock(meta.GapSeconds)} sem leitura dos sensores. Esse trecho não entra na média."));
        return notices;
    }

    private static string N(double v, int digits) => v.ToString("N" + digits, Pt);
    private static string Signed(double v, int digits) => (v < 0 ? "−" : "+") + N(Math.Abs(v), digits);

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes:00} min";
        return t.Minutes > 0 ? $"{t.Minutes} min {t.Seconds:00} s" : $"{t.Seconds} s";
    }
}
