using System.Text.RegularExpressions;

namespace HWBench.Core;

public enum WorkloadKind { Program, Game, StressTest }

/// <summary>O jogo, teste ou programa que mais usou a placa de vídeo.</summary>
public sealed record Workload(string Name, WorkloadKind Kind, string Exe)
{
    /// <summary>O nome pode vir do título da janela, que muda; o executável, não.</summary>
    public bool SameAs(Workload other) =>
        Exe.Equals(other.Exe, StringComparison.OrdinalIgnoreCase) || Name.Equals(other.Name, StringComparison.OrdinalIgnoreCase);
}

/// <param name="Usage">Uso da GPU por este programa, de 0 a 100.</param>
public sealed record WorkloadSample(Workload Workload, double Usage);

public interface IWorkloadSource
{
    /// <summary>Uso da GPU por programa desde a consulta anterior; nulo quando ainda não há o que medir.</summary>
    IReadOnlyList<WorkloadSample>? Read();
}

/// <summary>Soma o uso de cada programa durante a gravação para saber qual foi a carga principal.</summary>
public sealed class WorkloadTracker
{
    /// <summary>Abaixo desta média (%), é só o uso normal da área de trabalho.</summary>
    public const double MinimumAverage = 10;

    private readonly Dictionary<string, (Workload Workload, double Sum)> _byExe = new(StringComparer.OrdinalIgnoreCase);
    private int _reads;

    public void Add(IReadOnlyList<WorkloadSample> samples)
    {
        _reads++;
        foreach (var (workload, usage) in samples)
            _byExe[workload.Exe] = _byExe.TryGetValue(workload.Exe, out var x) ? (x.Workload, x.Sum + usage) : (workload, usage);
    }

    public Workload? Main
    {
        get
        {
            if (_byExe.Count == 0) return null;
            var top = _byExe.Values.MaxBy(x => x.Sum);
            return top.Sum / _reads >= MinimumAverage ? top.Workload : null;
        }
    }
}

/// <summary>Dá nome e tipo a um executável.</summary>
public static partial class WorkloadNames
{
    // Um "*" no fim aceita qualquer continuação: "FurMark_GUI", "MSI-Kombustor-x64"...
    private static readonly (string Exe, string Name)[] StressTests =
    [
        ("furmark*", "FurMark"), ("msi-kombustor*", "MSI Kombustor"), ("msikombustor*", "MSI Kombustor"), ("gputest*", "GpuTest"),
        ("occt*", "OCCT"), ("3dmark*", "3DMark"), ("superposition*", "Unigine Superposition"), ("heaven", "Unigine Heaven"), ("valley", "Unigine Valley"),
        ("cinebench*", "Cinebench"), ("geekbench*", "Geekbench"), ("octanebench*", "OctaneBench"), ("vray-benchmark*", "V-Ray Benchmark"),
        ("memtest_vulkan*", "memtest_vulkan"), ("aida64*", "AIDA64"), ("performancetest*", "PassMark PerformanceTest"),
    ];

    /// <summary>Partes do Windows, este programa e o que só fica no fundo: nunca são a carga da gravação.</summary>
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "dwm", "csrss", "explorer", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost",
        "HWBench", "msedgewebview2", "HWiNFO64", "HWiNFO32", "HWiNFO", "wallpaper32", "wallpaper64",
    };

    private static readonly string[] GameFolders = [@"\steamapps\common\", @"\XboxGames\", @"\Epic Games\", @"\Riot Games\", @"\GOG Galaxy\Games\", @"\EA Games\", @"\Ubisoft Game Launcher\games\"];

    private static readonly string[] GenericProducts = ["BootstrapPackagedGame", "Unreal Engine", "UnrealEngine", "UE4Game", "Unity", "Unity Player", "Godot Engine", "Java", "OpenJDK", "Microsoft® Windows® Operating System", "Sistema Operacional Microsoft® Windows®"];

    public static bool IsIgnored(string exe) => Ignored.Contains(exe);

    /// <param name="exe">Nome do executável, sem ".exe".</param>
    /// <param name="path">Caminho completo, quando o Windows permite ler.</param>
    /// <param name="storeName">Nome na loja (Steam), se houver.</param>
    /// <param name="knownGame">O Windows reconhece este executável como jogo.</param>
    public static Workload Identify(string exe, string? path, string? storeName, string? product, string? title, bool knownGame)
    {
        path ??= "";
        foreach (var (pattern, name) in StressTests)
            if (Matches(exe, pattern)) return new Workload(name, WorkloadKind.StressTest, exe);
        // Cada teste do 3DMark é um executável próprio, com nomes variados, dentro da pasta dele.
        if (path.Contains(@"\3DMark\", StringComparison.OrdinalIgnoreCase)) return new Workload("3DMark", WorkloadKind.StressTest, exe);

        var isGame = knownGame || GameFolders.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase));
        product = Clean(product);
        title = Clean(title);
        if (product is not null && GenericProducts.Any(g => Clean(g)!.Equals(product, StringComparison.OrdinalIgnoreCase)
            || g is "OpenJDK" or "Java" && product.StartsWith(g, StringComparison.OrdinalIgnoreCase))) product = null;
        // Jogos da Unreal costumam trazer o codinome do projeto no executável ("b1", "Nuts"); a janela tem o nome de verdade.
        var codename = isGame && path.Contains(@"\Binaries\Win", StringComparison.OrdinalIgnoreCase);
        var best = Clean(storeName) ?? (codename ? title ?? product : product ?? (isGame || IsJava(exe) ? title : null)) ?? UnrealSuffix().Replace(exe, "");
        return new Workload(best.Length <= 80 ? best : best[..80].TrimEnd(), isGame ? WorkloadKind.Game : WorkloadKind.Program, exe);
    }

    /// <summary>Procura em um appmanifest_*.acf da Steam o nome do jogo instalado nesta pasta.</summary>
    public static string? SteamName(string manifest, string folder)
    {
        string? Value(string key) => Regex.Match(manifest, $"\"{key}\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value : null;
        return folder.Equals(Value("installdir"), StringComparison.OrdinalIgnoreCase) ? Value("name") : null;
    }

    private static bool IsJava(string exe) => exe.Equals("javaw", StringComparison.OrdinalIgnoreCase) || exe.Equals("java", StringComparison.OrdinalIgnoreCase);

    private static bool Matches(string exe, string pattern) => pattern[^1] == '*'
        ? exe.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
        : exe.Equals(pattern, StringComparison.OrdinalIgnoreCase);

    private static string? Clean(string? text)
    {
        var clean = Spaces().Replace(Marks().Replace(text ?? "", ""), " ").Trim();
        return clean.Length > 0 ? clean : null;
    }

    [GeneratedRegex(@"[™®©\p{C}]|\((TM|R|C)\)|\((32|64)-bit[^)]*\)", RegexOptions.IgnoreCase)]
    private static partial Regex Marks();
    [GeneratedRegex("-Win(64|GDK)-Shipping$", RegexOptions.IgnoreCase)]
    private static partial Regex UnrealSuffix();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
