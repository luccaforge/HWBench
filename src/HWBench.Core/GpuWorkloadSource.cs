using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace HWBench.Core;

/// <summary>
/// Mede quanto cada programa usa a GPU pelos contadores do Windows, os mesmos do Gerenciador de Tarefas.
/// Não precisa de administrador nem toca no processo do jogo. Não é seguro para uso concorrente.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class GpuWorkloadSource : IWorkloadSource, IDisposable
{
    /// <summary>Uso (%) a partir do qual vale a pena descobrir o nome do programa.</summary>
    private const double Relevant = 3;
    /// <summary>O contador dá a média desde a consulta anterior; se ela for antiga, a média não serve.</summary>
    private static readonly TimeSpan MaxInterval = TimeSpan.FromSeconds(20);

    private readonly Dictionary<int, Workload?> _known = [];
    private nint _query, _counter;
    private bool _unavailable;
    private long _lastCollect;

    public IReadOnlyList<WorkloadSample>? Read()
    {
        if (_unavailable || !Open()) return null;
        var first = _lastCollect == 0 || Stopwatch.GetElapsedTime(_lastCollect) > MaxInterval;
        if (PdhCollectQueryData(_query) != 0) return null;
        _lastCollect = Stopwatch.GetTimestamp();
        if (first || UsageByProcess() is not { } usage) return null;

        // Um número de processo encerrado pode voltar em outro programa.
        foreach (var gone in _known.Keys.Where(pid => !usage.ContainsKey(pid)).ToList()) _known.Remove(gone);
        var result = new List<WorkloadSample>();
        foreach (var (pid, percent) in usage)
        {
            if (percent < Relevant) continue;
            if (!_known.TryGetValue(pid, out var workload)) _known[pid] = workload = Identify(pid);
            if (workload is not null) result.Add(new WorkloadSample(workload, Math.Min(100, percent)));
        }
        return result;
    }

    private bool Open()
    {
        if (_query != 0) return true;
        if (PdhOpenQuery(null, 0, out _query) == 0
            && PdhAddEnglishCounter(_query, @"\GPU Engine(*)\Utilization Percentage", 0, out _counter) == 0) return true;
        // Driver antigo ou contadores desligados: a gravação segue sem o nome do jogo.
        Dispose();
        _unavailable = true;
        return false;
    }

    private Dictionary<int, double>? UsageByProcess()
    {
        const uint asDouble = 0x200, noCap = 0x8000, moreData = 0x800007D2;
        const int itemSize = 24, statusAt = 8, valueAt = 16; // PDH_FMT_COUNTERVALUE_ITEM_W
        uint size = 0;
        if (PdhGetFormattedCounterArray(_counter, asDouble | noCap, ref size, out _, 0) != moreData) return null;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(_counter, asDouble | noCap, ref size, out var count, buffer) != 0) return null;
            var engines = new List<(string, double)>((int)count);
            for (var i = 0; i < count; i++)
            {
                var item = buffer + i * itemSize;
                var valid = Marshal.ReadInt32(item, statusAt) is 0 or 1;
                engines.Add((Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "", valid ? BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, valueAt)) : 0));
            }
            return Summarize(engines);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>
    /// Junta "pid_1234_luid_..._engtype_3D" por processo. Vale o motor mais usado, como no Gerenciador de Tarefas,
    /// sem contar vídeo e cópia: assistir a um vídeo não é forçar a placa.
    /// </summary>
    public static Dictionary<int, double> Summarize(IEnumerable<(string Instance, double Percent)> engines)
    {
        var result = new Dictionary<int, double>();
        foreach (var (instance, percent) in engines)
        {
            var parts = instance.Split('_', 3);
            if (parts.Length < 3 || parts[0] != "pid" || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var pid)) continue;
            var type = instance[(instance.LastIndexOf("engtype_", StringComparison.OrdinalIgnoreCase) + 8)..];
            var counts = !type.StartsWith("Video", StringComparison.OrdinalIgnoreCase) && !type.StartsWith("Copy", StringComparison.OrdinalIgnoreCase);
            result[pid] = Math.Max(result.GetValueOrDefault(pid), counts ? percent : 0);
        }
        return result;
    }

    private static Workload? Identify(int pid)
    {
        var path = HwinfoProcess.ExecutablePath(pid);
        string exe = "", title = "";
        try
        {
            using var process = Process.GetProcessById(pid);
            exe = process.ProcessName;
            title = process.MainWindowTitle;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { /* já fechou ou é protegido */ }
        if (path is not null) exe = Path.GetFileNameWithoutExtension(path);
        if (exe.Length == 0 || WorkloadNames.IsIgnored(exe)) return null;
        return WorkloadNames.Identify(exe, path, SteamName(path), Product(path), title, IsKnownGame(path));
    }

    private static string? Product(string? path)
    {
        if (path is null) return null;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return string.IsNullOrWhiteSpace(info.ProductName) ? info.FileDescription : info.ProductName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? SteamName(string? path)
    {
        const string common = @"\steamapps\common\";
        var at = path?.IndexOf(common, StringComparison.OrdinalIgnoreCase) ?? -1;
        if (at < 0) return null;
        var folder = path![(at + common.Length)..].Split('\\')[0];
        try
        {
            foreach (var file in Directory.EnumerateFiles(path[..(at + @"\steamapps".Length)], "appmanifest_*.acf"))
                if (WorkloadNames.SteamName(File.ReadAllText(file), folder) is { } name) return name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* fica o nome da pasta */ }
        return folder;
    }

    /// <summary>O Windows guarda os jogos que já reconheceu, de qualquer loja, para o Modo de Jogo.</summary>
    private static bool IsKnownGame(string? path)
    {
        if (path is null) return false;
        try
        {
            using var games = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
            foreach (var name in games?.GetSubKeyNames() ?? [])
            {
                using var game = games!.OpenSubKey(name);
                if (path.Equals(game?.GetValue("MatchedExeFullPath") as string, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { /* segue sem esta pista */ }
        return false;
    }

    public void Dispose()
    {
        if (_query != 0) _ = PdhCloseQuery(_query);
        _query = 0;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")] private static extern uint PdhOpenQuery(string? source, nint userData, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")] private static extern uint PdhAddEnglishCounter(nint query, string path, nint userData, out nint counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")] private static extern uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint size, out uint count, nint items);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(nint query);
}
