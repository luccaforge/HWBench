using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace HWBench.Core;

/// <summary>Descobre por que a memória compartilhada não existe: HWiNFO fechado, opção desligada ou ainda não aplicada.</summary>
[SupportedOSPlatform("windows")]
public static class HwinfoProcess
{
    public enum Status { NotRunning, OptionOff, OptionSaved }

    public static Status Check()
    {
        foreach (var name in new[] { "HWiNFO64", "HWiNFO32", "HWiNFO" })
        {
            var found = Process.GetProcessesByName(name);
            try
            {
                if (found.Length > 0) return IsOptionSaved(found[0].Id, name) ? Status.OptionSaved : Status.OptionOff;
            }
            finally
            {
                foreach (var p in found) p.Dispose();
            }
        }
        return Status.NotRunning;
    }

    public static bool HasOption(IEnumerable<string> ini) =>
        ini.Any(line => line.Replace(" ", "").Equals("SensorsSM=1", StringComparison.OrdinalIgnoreCase));

    private static bool IsOptionSaved(int processId, string name)
    {
        // O arquivo .INI fica ao lado do executável, com o mesmo nome.
        var exe = ExecutablePath(processId)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), name, name + ".exe");
        try { return HasOption(File.ReadLines(Path.ChangeExtension(exe, ".INI"))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>O HWiNFO e alguns jogos rodam como administrador, então Process.MainModule não funciona aqui.</summary>
    internal static string? ExecutablePath(int processId)
    {
        const int queryLimitedInformation = 0x1000;
        var handle = OpenProcess(queryLimitedInformation, false, processId);
        if (handle == 0) return null;
        try
        {
            var buffer = new char[1024];
            var length = buffer.Length;
            return QueryFullProcessImageName(handle, 0, buffer, ref length) ? new string(buffer, 0, length) : null;
        }
        finally { CloseHandle(handle); }
    }

    [DllImport("kernel32.dll")] private static extern nint OpenProcess(int access, bool inherit, int processId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(nint process, int flags, [Out] char[] name, ref int size);
}
