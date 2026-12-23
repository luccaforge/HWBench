using System.Globalization;
using System.Text;

namespace HWBench.Core;

/// <summary>Exporta as amostras no formato que o Excel em português abre direto (";" e vírgula decimal).</summary>
public static class CsvExporter
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    public static void Write(Session session, string path)
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var series = session.Data.Series;
        w.WriteLine(string.Join(';', new[] { "Tempo (s)" }
            .Concat(series.Select(s => $"{s.Info.Device} | {s.Info.Label} [{s.Info.Unit}]")).Select(Quote)));
        WriteStats("Mínimo", s => s.Min);
        WriteStats("Média", s => s.Avg);
        WriteStats("Máximo", s => s.Max);
        for (var i = 0; i < session.Data.Times.Count; i++)
            w.WriteLine(string.Join(';', new[] { Num(session.Data.Times[i]) }.Concat(series.Select(s => Num(s.Values[i])))));

        void WriteStats(string name, Func<SensorStats, double> pick) =>
            w.WriteLine(string.Join(';', new[] { name }.Concat(series.Select(s => Num(s.Stats is null ? null : pick(s.Stats))))));
    }

    private static string Num(double? v) => v?.ToString("0.####", Pt) ?? "";
    private static string Quote(string s) => '"' + s.Replace("\"", "\"\"") + '"';
}
