using HWBench.Core;

namespace HWBench.Tests;

public class RecordingTests
{
    private static readonly SensorInfo Temp = Make.Sensor("GPU Temperature");
    private static readonly SensorInfo Power = Make.Sensor("Total Board Power (TBP)", ReadingType.Power, "W");

    [Fact]
    public void Calcula_min_med_max_e_interrompe_o_traco_na_perda()
    {
        var r = new Recorder("x1", "n", "", 25, DateTimeOffset.Now);
        r.Add(0, Make.Snap(1, (Temp, 40)));
        r.Add(2, Make.Snap(2, (Temp, 60), (Power, 100)));
        r.MarkGap(4);
        r.MarkGap(5);
        r.Add(12, Make.Snap(3, (Temp, 80), (Power, null)));
        r.Add(100, Make.Snap(4, (Temp, 60), (Power, 200))); // o PC dormiu: ninguém avisou da perda
        var s = r.Build(102, false);

        Assert.Equal(new SensorStats(40, 60, 80, 4), s.Data.Series[0].Stats);
        Assert.Equal(new SensorStats(100, 150, 200, 2), s.Data.Series[1].Stats);
        Assert.Equal([40, 60, null, 80, null, 60], s.Data.Series[0].Values);
        Assert.Equal([null, 100, null, null, null, 200], s.Data.Series[1].Values);
        Assert.All(s.Data.Series, x => Assert.Equal(s.Data.Times.Count, x.Values.Count));
        Assert.Equal(s.Data.Times.Order(), s.Data.Times);
        Assert.Equal(2, s.Meta.Gaps);
        Assert.Equal(98, s.Meta.GapSeconds);
        Assert.Equal(4, s.Meta.SampleCount);
        Assert.Equal(60, s.Meta.Highlights.Single(h => h.Slot == "gpuTemp").Stats.Avg);
    }

    [Fact]
    public void Salva_reabre_edita_e_ignora_arquivo_estragado()
    {
        using var dir = new TempFolder();
        var store = new SessionStore(dir.Path);
        var s = Make.Session(24.5, 60, (Temp, 70), (Power, null));
        store.Save(s);
        File.WriteAllText(Path.Combine(dir.Path, "ruim.json.gz"), "isto não é gzip");

        var back = store.Load(s.Meta.Id);
        Assert.Equal(24.5, back.Meta.Ambient);
        Assert.Equal(s.Data.Times, back.Data.Times);
        Assert.Equal(s.Data.Series[0].Values, back.Data.Series[0].Values);
        Assert.Equal(s.Data.Series[0].Info, back.Data.Series[0].Info);
        Assert.Null(back.Data.Series[1].Stats);

        store.Update(s.Meta.Id, "Pasta nova ção", "obs", null);
        var list = store.List(out var bad);
        Assert.Equal("Pasta nova ção", Assert.Single(list).Name);
        Assert.Null(list[0].Ambient);
        Assert.Equal(["ruim.json.gz"], bad);
        Assert.Equal(s.Data.Series[0].Values, store.Load(s.Meta.Id).Data.Series[0].Values);
    }

    [Theory]
    [InlineData("..\\fora")]
    [InlineData("a/b")]
    [InlineData("")]
    public void Recusa_id_que_sairia_da_pasta(string id) =>
        Assert.Throws<ArgumentException>(() => new SessionStore("x").PathOf(id));

    [Fact]
    public void Exporta_csv_em_formato_brasileiro()
    {
        using var dir = new TempFolder();
        var path = Path.Combine(dir.Path, "a.csv");
        CsvExporter.Write(Make.Session(null, 4, (Temp, 70.5)), path);
        var lines = File.ReadAllLines(path);
        Assert.Equal("\"Tempo (s)\";\"Gpu | GPU Temperature [°C]\"", lines[0]);
        Assert.Equal("Média;70,5", lines[2]);
        Assert.Equal("2;70,5", lines[^1]);
    }

    [Fact]
    public void Motor_grava_perde_a_leitura_reconecta_e_para_sozinho()
    {
        using var dir = new TempFolder();
        var store = new SessionStore(dir.Path);
        var source = new FakeSource();
        using var engine = new MonitorEngine(source, store);
        var states = new List<SourceState>();
        SessionMeta? done = null;
        engine.StateChanged += states.Add;
        engine.AutoStopped += m => done = m;

        engine.Step(0);
        Assert.Throws<InvalidOperationException>(() => engine.StartRecording(new("a", "", null, null), 0));

        void Poll(double t, double v) { source.Next = new(SourceState.Connected, Make.Snap((long)(t * 10) + 1, (Temp, v))); engine.Step(t); }
        Poll(1, 99); // antes da gravação: não pode entrar nas estatísticas
        engine.StartRecording(new("a", "", 25, 300), 2);
        Assert.Throws<InvalidOperationException>(() => engine.StartRecording(new("b", "", null, null), 2));
        engine.Step(2.5); // mesma leitura: não conta de novo
        Poll(3, 50);
        Poll(65, 60); // também dispara a cópia parcial
        Assert.True(Assert.Single(store.List(out _)).Partial);

        source.Next = new(SourceState.SharedMemoryOff);
        engine.Step(70);
        engine.Step(71);
        Poll(100, 70);
        for (var t = 102; done is null && t < 400; t += 2) Poll(t, 60);

        Assert.NotNull(done);
        Assert.False(done.Partial);
        Assert.Equal(300, done.DurationSeconds);
        var saved = store.Load(done.Id);
        Assert.Equal((50, 70), (saved.Data.Series[0].Stats!.Min, saved.Data.Series[0].Stats!.Max));
        Assert.Contains(SourceState.SharedMemoryOff, states);
        Assert.Equal(SourceState.Connected, states[^1]);
        Assert.Single(store.List(out _));
        Assert.Null(engine.Current.Recording);
    }

    [Fact]
    public void Dados_parados_viram_aviso_e_fechar_salva_a_gravacao()
    {
        using var dir = new TempFolder();
        var store = new SessionStore(dir.Path);
        var source = new FakeSource { Next = new(SourceState.Connected, Make.Snap(1, (Temp, 50))) };
        var engine = new MonitorEngine(source, store);
        engine.Step(0);
        engine.StartRecording(new("a", "", null, null), 0);
        source.Next = new(SourceState.Connected, Make.Snap(2, (Temp, 51)));
        engine.Step(1);
        engine.Step(20);
        Assert.Equal(SourceState.Stale, engine.Current.State);
        engine.Dispose();
        Assert.False(Assert.Single(store.List(out _)).Partial);
    }

    [Fact]
    public void Conta_a_leitura_que_ja_faltava_no_inicio()
    {
        var r = new Recorder("x1", "n", "", null, DateTimeOffset.Now);
        r.MarkGap(1);
        r.Add(100, Make.Snap(1, (Temp, 50)));
        var s = r.Build(101, false);
        Assert.Equal((1, 100.0, 1), (s.Meta.Gaps, s.Meta.GapSeconds, s.Meta.SampleCount));
        Assert.Equal([0, 100], s.Data.Times);
        Assert.Equal([null, 50], s.Data.Series[0].Values);
    }

    [Fact]
    public void Leituras_no_mesmo_segundo_contam_quando_os_valores_mudam()
    {
        using var dir = new TempFolder();
        var source = new FakeSource { Next = new(SourceState.Connected, Make.Snap(1, (Temp, 50), (Power, null))) };
        using var engine = new MonitorEngine(source, new SessionStore(dir.Path));
        engine.Step(0);
        engine.StartRecording(new("a", "", null, null), 0);
        engine.Step(0.5);
        source.Next = new(SourceState.Connected, Make.Snap(1, (Temp, 51), (Power, null)));
        engine.Step(1);
        engine.Step(1.5);
        Assert.Equal(1, engine.Current.Recording!.Samples);
    }

    [Fact]
    public void Avisa_quando_nao_consegue_salvar_ao_sair()
    {
        using var dir = new TempFolder();
        var blocked = Path.Combine(dir.Path, "arquivo");
        File.WriteAllText(blocked, ""); // um arquivo no lugar da pasta
        var source = new FakeSource { Next = new(SourceState.Connected, Make.Snap(1, (Temp, 50))) };
        var engine = new MonitorEngine(source, new SessionStore(blocked));
        var failures = new List<string>();
        engine.Failed += failures.Add;
        engine.Step(0);
        engine.StartRecording(new("a", "", null, null), 0);
        source.Next = new(SourceState.Connected, Make.Snap(2, (Temp, 51)));
        engine.Step(1);
        engine.Dispose();
        Assert.Contains("Não foi possível salvar a gravação ao sair", Assert.Single(failures));
    }

    [Fact]
    public void Destaque_guarda_a_chave_e_registro_antigo_sem_ela_ainda_abre()
    {
        Assert.Equal(Temp.Key, Assert.Single(Make.Session(null, 1, (Temp, 50)).Meta.Highlights).Key);
        var old = System.Text.Json.JsonSerializer.Deserialize<Highlight>("""{"slot":"gpuTemp","label":"GPU","unit":"°C","stats":{"min":1,"avg":2,"max":3,"count":4}}""", SessionStore.Json)!;
        Assert.Null(old.Key);
        Assert.Equal(2, old.Stats.Avg);
    }

    [Fact]
    public void Arquivo_aberto_em_outro_programa_vira_mensagem_em_portugues()
    {
        using var dir = new TempFolder();
        var path = Path.Combine(dir.Path, "a.csv");
        using var excel = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        var error = Assert.ThrowsAny<IOException>(() => CsvExporter.Write(Make.Session(null, 4, (Temp, 70.5)), path));
        Assert.Equal("O arquivo está aberto em outro programa. Feche-o e tente de novo.", ErrorText.Of(error));
    }
}
