using HWBench.Core;

namespace HWBench.Tests;

public class LiveHistoryTests
{
    private static readonly SensorInfo Temp = Make.Sensor("GPU Temperature");
    private static readonly SensorInfo Fan = Make.Sensor("GPU Fan", ReadingType.Fan, "RPM");

    [Fact]
    public void Mantem_a_ultima_hora_e_acompanha_a_troca_de_sensores()
    {
        var h = new LiveHistory();
        h.SetSensors([Temp]);
        h.MarkGap(0); // sem leituras não há traço para interromper
        h.Add(1000, [40]);
        h.MarkGap(2000);
        h.SetSensors([Fan, Temp]);
        h.Add(3000, [900, null]);
        var data = h.Copy();
        Assert.Equal([1000, 2000, 3000], data.Times);
        Assert.Equal([null, null, 900], data.Values[0]);
        Assert.Equal([40, null, null], data.Values[1]);

        for (var t = 4000; t <= 2 * LiveHistory.WindowMs; t += 1000) h.Add(t, [t, 50]);
        data = h.Copy();
        Assert.InRange(data.Times.Count, 3600, 3725);
        Assert.All(data.Values, v => Assert.Equal(data.Times.Count, v.Count));
        Assert.Equal(data.Times.Select(t => (double?)t), data.Values[0]);
    }

    [Fact]
    public void Motor_devolve_o_historico_com_a_perda_de_leitura()
    {
        using var dir = new TempFolder();
        var source = new FakeSource();
        using var engine = new MonitorEngine(source, new SessionStore(dir.Path));
        source.Next = new(SourceState.Connected, Make.Snap(1, (Temp, 40)));
        engine.Step(0);
        source.Next = new(SourceState.HwinfoNotRunning);
        engine.Step(1);
        engine.Step(2);
        source.Next = new(SourceState.Connected, Make.Snap(2, (Temp, 50)));
        engine.Step(3);
        var view = engine.View;
        Assert.Equal([40, null, 50], view.History.Values[0]);
        Assert.Equal(view.Last!.Time, view.History.Times[^1]);
        Assert.Equal(new SensorStats(40, 45, 50, 2), view.Last.Stats[0]);
    }
}
