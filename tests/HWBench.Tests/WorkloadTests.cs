using HWBench.Core;

namespace HWBench.Tests;

public class WorkloadTests
{
    private static readonly Workload Game = new("Elden Ring", WorkloadKind.Game, "eldenring");
    private static readonly Workload Browser = new("Google Chrome", WorkloadKind.Program, "chrome");

    [Theory]
    [InlineData("FurMark_GUI", @"C:\FurMark\FurMark_GUI.exe", null, "Geeks3D", "x", false, "FurMark", WorkloadKind.StressTest)]
    [InlineData("TimeSpyWorkload", @"C:\ProgramData\UL\3DMark\chops\TimeSpyWorkload.exe", null, null, null, false, "3DMark", WorkloadKind.StressTest)]
    [InlineData("eldenring", @"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\eldenring.exe", "ELDEN RING", "outro", "outro", false, "ELDEN RING", WorkloadKind.Game)]
    [InlineData("Cyberpunk2077", @"C:\Jogos\Cyberpunk2077.exe", null, "Cyberpunk 2077", "Cyberpunk 2077 (C) 2020", true, "Cyberpunk 2077", WorkloadKind.Game)]
    [InlineData("ItTakesTwo", @"D:\J\Nuts\Binaries\Win64\ItTakesTwo.exe", null, "Nuts", "It Takes Two™ (64-bit, PCD3D_SM5)", true, "It Takes Two", WorkloadKind.Game)]
    [InlineData("VALORANT-Win64-Shipping", @"C:\Riot Games\VALORANT\Binaries\Win64\VALORANT-Win64-Shipping.exe", null, null, "", true, "VALORANT", WorkloadKind.Game)]
    [InlineData("javaw", @"C:\j\javaw.exe", null, "OpenJDK Platform 21", "Minecraft 1.21", false, "Minecraft 1.21", WorkloadKind.Program)]
    [InlineData("chrome", @"C:\c\chrome.exe", null, "Google Chrome", "Minha conta - Google Chrome", false, "Google Chrome", WorkloadKind.Program)]
    [InlineData("algo", null, null, null, "Documento particular", false, "algo", WorkloadKind.Program)]
    public void Da_nome_e_tipo(string exe, string? path, string? store, string? product, string? title, bool known, string name, WorkloadKind kind) =>
        Assert.Equal(new Workload(name, kind, exe), WorkloadNames.Identify(exe, path, store, product, title, known));

    [Fact]
    public void Le_o_nome_da_steam_pela_pasta()
    {
        const string manifest = "\"AppState\"\n{\n\t\"appid\"\t\t\"1\"\n\t\"name\"\t\t\"ELDEN RING NIGHTREIGN\"\n\t\"installdir\"\t\t\"Nightreign\"\n}";
        Assert.Equal("ELDEN RING NIGHTREIGN", WorkloadNames.SteamName(manifest, "nightreign"));
        Assert.Null(WorkloadNames.SteamName(manifest, "Terraria"));
    }

    [Fact]
    public void Soma_por_processo_sem_contar_video_e_copia()
    {
        var usage = GpuWorkloadSource.Summarize([
            ("pid_10_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 40), ("pid_10_luid_0x0_0x1_phys_0_eng_1_engtype_Compute 0", 70),
            ("pid_20_luid_0x0_0x1_phys_0_eng_2_engtype_VideoDecode", 90), ("pid_20_luid_0x0_0x1_phys_0_eng_3_engtype_Copy", 90), ("estranho", 99)]);
        Assert.Equal(new Dictionary<int, double> { [10] = 70, [20] = 0 }, usage);
    }

    [Fact]
    public void Vale_a_maior_carga_da_gravacao_e_uso_leve_nao_conta()
    {
        var t = new WorkloadTracker();
        Assert.Null(t.Main);
        t.Add([new(Browser, 8)]);
        Assert.Null(t.Main);
        t.Add([new(Browser, 30), new(Game, 20)]);
        t.Add([new(Game, 95)]);
        Assert.Equal(Game, t.Main);
        for (var i = 0; i < 20; i++) t.Add([]);
        Assert.Null(t.Main);
    }

    private sealed class FakeWorkloads : IWorkloadSource
    {
        public int Reads;
        public IReadOnlyList<WorkloadSample>? Read() => Reads++ == 0 ? null : [new(Game, 90)];
    }

    [Fact]
    public void Motor_so_consulta_gravando_e_coloca_no_registro()
    {
        using var dir = new TempFolder();
        var store = new SessionStore(dir.Path);
        var temp = Make.Sensor("GPU Temperature");
        var source = new FakeSource();
        var workloads = new FakeWorkloads();
        using var engine = new MonitorEngine(source, store, workloads);
        void Poll(double t) { source.Next = new(SourceState.Connected, Make.Snap((long)t + 1, (temp, 50 + t))); engine.Step(t); }

        for (var t = 0; t < 10; t++) Poll(t);
        Assert.Equal(0, workloads.Reads);
        engine.StartRecording(new("a", "", null, null), 10);
        for (var t = 10; t <= 20; t++) Poll(t);
        Assert.Equal(3, workloads.Reads);
        Assert.Equal(Game, engine.Current.Recording!.Workload);
        var id = engine.StopRecording(21).Id;
        store.Update(id, "outro nome", "", null);
        Assert.Equal(Game, store.List(out _).Single().Workload);
    }

    [Fact]
    public void Compara_avisando_so_quando_a_carga_e_outra()
    {
        static Session With(Workload? w)
        {
            var s = Make.Session(25, 60, (Make.Sensor("GPU Temperature"), 70));
            return s with { Meta = s.Meta with { Workload = w } };
        }
        Assert.Contains("Elden Ring antes e Google Chrome agora", Assert.Single(Comparer.Compare(With(Game), With(Browser)).Notices).Text);
        Assert.Empty(Comparer.Compare(With(Game), With(Game with { Name = "Título mudou" })).Notices);
        Assert.Empty(Comparer.Compare(With(null), With(Game)).Notices); // registro antigo
    }

    [Fact]
    public void Consulta_de_verdade_nao_falha()
    {
        using var source = new GpuWorkloadSource();
        Assert.Null(source.Read()); // a primeira só marca o início
        Thread.Sleep(300);
        _ = source.Read(); // no GitHub não há GPU, então o resultado pode ser vazio
    }
}
