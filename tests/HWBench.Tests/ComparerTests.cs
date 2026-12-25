using HWBench.Core;

namespace HWBench.Tests;

public class ComparerTests
{
    private static readonly SensorInfo Temp = Make.Sensor("GPU Temperature");
    private static readonly SensorInfo Distance = Make.Sensor("Core 0 Distance to TjMAX", hw: HardwareKind.Cpu);
    private static readonly SensorInfo Power = Make.Sensor("Total Board Power (TBP)", ReadingType.Power, "W");

    private static ComparisonRow Row(Comparison c, SensorInfo s) => c.Rows.Single(r => r.Key == s.Key);

    [Fact]
    public void Desconta_o_ambiente_so_das_temperaturas()
    {
        var c = Comparer.Compare(
            Make.Session(30, 600, (Temp, 80), (Distance, 20), (Power, 150)),
            Make.Session(25, 600, (Temp, 70), (Distance, 30), (Power, 150)));
        Assert.Equal(-10, Row(c, Temp).Delta.Avg, 6);
        Assert.Equal(-5, Row(c, Temp).Adjusted!.Avg, 6);
        Assert.Equal(Verdict.Better, Row(c, Temp).Verdict);
        Assert.Equal(5, Row(c, Distance).Adjusted!.Avg, 6);
        Assert.Equal(Verdict.Better, Row(c, Distance).Verdict);
        Assert.Null(Row(c, Power).Adjusted);
        Assert.Equal(Verdict.Neutral, Row(c, Power).Verdict);
        Assert.Empty(c.Notices);
    }

    [Fact]
    public void Diferenca_entre_sensores_nao_desconta_o_ambiente()
    {
        var delta = Make.Sensor("GPU Hotspot Delta");
        var hotspot = Make.Sensor("GPU GCD Hotspot");
        var c = Comparer.Compare(Make.Session(30, 600, (delta, 20), (hotspot, 90)), Make.Session(25, 600, (delta, 12), (hotspot, 80)));
        Assert.Null(Row(c, delta).Adjusted);
        Assert.Equal(Verdict.Better, Row(c, delta).Verdict);
        Assert.Equal("gpuHotspot", Row(c, hotspot).Slot);
        Assert.Equal(-5, Row(c, hotspot).Adjusted!.Avg, 6);
    }

    [Fact]
    public void Ambiente_mais_frio_nao_vira_melhora()
    {
        var c = Comparer.Compare(Make.Session(30, 600, (Temp, 80)), Make.Session(20, 600, (Temp, 72)));
        Assert.Equal(-8, Row(c, Temp).Delta.Avg, 6);
        Assert.Equal(2, Row(c, Temp).Adjusted!.Avg, 6);
        Assert.Equal(Verdict.Worse, Row(c, Temp).Verdict);
    }

    [Fact]
    public void Avisa_quando_falta_ambiente_ou_a_carga_mudou()
    {
        var c = Comparer.Compare(Make.Session(null, 600, (Temp, 80), (Power, 150)), Make.Session(25, 100, (Temp, 79.8), (Power, 100)));
        Assert.Null(Row(c, Temp).Adjusted);
        Assert.Equal(Verdict.Same, Row(c, Temp).Verdict);
        Assert.Contains(c.Notices, n => n.Text.Contains("no registro de antes"));
        Assert.Contains(c.Notices, n => n.Text.Contains("consumo médio da GPU mudou −33%"));
        Assert.Contains(c.Notices, n => n.Text.Contains("10 min 00 s e 1 min 40 s"));
    }

    [Fact]
    public void Separa_sensores_ausentes_e_casa_pelo_nome_quando_a_instancia_muda()
    {
        var moved = Temp with { Key = "outra-instancia" };
        var c = Comparer.Compare(
            Make.Session(null, 60, (Temp, 80), (Power, 100)),
            Make.Session(null, 60, (moved, 70), (Distance, 30)));
        Assert.Equal(Temp.Key, Row(c, moved).KeyBefore);
        Assert.Equal([Power], c.OnlyBefore);
        Assert.Equal([Distance], c.OnlyAfter);
    }

    [Fact]
    public void Sensores_em_fahrenheit_convertem_o_ambiente_e_o_limite()
    {
        var f = Make.Sensor("GPU Temperature", unit: "°F");
        var c = Comparer.Compare(Make.Session(30, 600, (f, 176)), Make.Session(25, 600, (f, 167))); // caiu 5 °C, igual ao ambiente
        Assert.Equal(0, Row(c, f).Adjusted!.Avg, 6);
        Assert.Equal(Verdict.Same, Row(Comparer.Compare(Make.Session(null, 600, (f, 176)), Make.Session(null, 600, (f, 175.2))), f).Verdict);
    }
}
