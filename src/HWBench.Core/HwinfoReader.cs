using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Text;

namespace HWBench.Core;

/// <summary>
/// Lê os sensores da memória compartilhada do HWiNFO ("Shared Memory Support").
/// O mapa é reaberto a cada leitura: mantê-lo aberto esconderia o desligamento da opção.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class HwinfoReader(
    string mapName = @"Global\HWiNFO_SENS_SM2",
    string mutexName = @"Global\HWiNFO_SM2_MUTEX",
    Func<HwinfoProcess.Status>? probe = null) : ISensorSource
{
    public ReadResult Read()
    {
        byte[]? block;
        try
        {
            using var map = MemoryMappedFile.OpenExisting(mapName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            block = CopyBlock(view);
        }
        catch (FileNotFoundException)
        {
            return new ReadResult((probe ?? HwinfoProcess.Check)() switch
            {
                HwinfoProcess.Status.NotRunning => SourceState.HwinfoNotRunning,
                HwinfoProcess.Status.OptionSaved => SourceState.RestartNeeded,
                _ => SourceState.SharedMemoryOff,
            });
        }
        catch (UnauthorizedAccessException)
        {
            return new ReadResult(SourceState.AccessDenied);
        }

        var snapshot = block is null ? null : HwinfoParser.Parse(block);
        return snapshot is null
            ? new ReadResult(SourceState.SharedMemoryOff)
            : new ReadResult(SourceState.Connected, snapshot);
    }

    private byte[]? CopyBlock(MemoryMappedViewAccessor view)
    {
        using var mutex = OpenMutex();
        var owned = false;
        try
        {
            if (mutex is not null)
            {
                try { owned = mutex.WaitOne(200); }
                catch (AbandonedMutexException) { owned = true; }
            }

            // Sem o mutex, uma escrita pode acontecer no meio da cópia; o poll_time denuncia isso.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var header = new byte[HwinfoParser.HeaderSize];
                if (view.Capacity < header.Length) return null;
                view.ReadArray(0, header, 0, header.Length);
                var size = HwinfoParser.RequiredSize(header);
                if (size is null || size > view.Capacity) return null;

                var block = new byte[size.Value];
                view.ReadArray(0, block, 0, block.Length);
                if (view.ReadInt64(HwinfoParser.PollTimeOffset) == HwinfoParser.PollTime(header)) return block;
            }
            return null;
        }
        finally
        {
            if (owned) mutex!.ReleaseMutex();
        }
    }

    private Mutex? OpenMutex()
    {
        try { return Mutex.TryOpenExisting(mutexName, out var m) ? m : null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}

/// <summary>Interpreta o bloco descrito em hwisenssm2.h (estruturas sem alinhamento, pack 1).</summary>
public static class HwinfoParser
{
    public const int HeaderSize = 44;
    public const int PollTimeOffset = 12;

    private const int StringLen = 128, UnitLen = 16;
    private const int SensorBaseSize = 8 + 2 * StringLen;                      // 264
    private const int ReadingBaseSize = 12 + 2 * StringLen + UnitLen + 4 * 8;  // 316
    private const int MaxElements = 20_000;

    public static long PollTime(ReadOnlySpan<byte> header) =>
        BinaryPrimitives.ReadInt64LittleEndian(header[PollTimeOffset..]);

    /// <summary>Tamanho total do bloco, ou nulo se o cabeçalho for inválido ou estiver inativo ("DEAD").</summary>
    public static int? RequiredSize(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderSize) return null;
        var signature = header[..4];
        if (!signature.SequenceEqual("HWiS"u8) && !signature.SequenceEqual("SiWH"u8)) return null;

        var h = new Header(header);
        if (h.SensorSize < SensorBaseSize || h.ReadingSize < ReadingBaseSize) return null;
        if (h.SensorCount > MaxElements || h.ReadingCount > MaxElements) return null;
        if (h.SensorOffset < HeaderSize || h.ReadingOffset < HeaderSize) return null;

        var end = Math.Max((long)h.SensorOffset + (long)h.SensorSize * h.SensorCount,
                           (long)h.ReadingOffset + (long)h.ReadingSize * h.ReadingCount);
        return end > 256 * 1024 * 1024 ? null : (int)end;
    }

    public static Snapshot? Parse(ReadOnlySpan<byte> block)
    {
        if (RequiredSize(block) is not { } size || size > block.Length) return null;
        var h = new Header(block);

        var devices = new (uint Id, uint Instance, string Orig, string User)[h.SensorCount];
        for (var i = 0; i < devices.Length; i++)
        {
            var e = block.Slice((int)(h.SensorOffset + h.SensorSize * i), (int)h.SensorSize);
            var orig = Ansi(e.Slice(8, StringLen));
            var user = Utf8Extension(e, SensorBaseSize, StringLen) ?? Ansi(e.Slice(8 + StringLen, StringLen));
            devices[i] = (U32(e, 0), U32(e, 4), orig, user.Length > 0 ? user : orig);
        }

        var sensors = new List<SensorInfo>((int)h.ReadingCount);
        var values = new List<double?>((int)h.ReadingCount);
        var seen = new Dictionary<string, int>();
        for (var i = 0; i < h.ReadingCount; i++)
        {
            var e = block.Slice((int)(h.ReadingOffset + h.ReadingSize * i), (int)h.ReadingSize);
            var type = U32(e, 0);
            var deviceIndex = U32(e, 4);
            if (type == 0 || deviceIndex >= devices.Length) continue;

            var device = devices[deviceIndex];
            var labelOrig = Ansi(e.Slice(12, StringLen));
            var label = Utf8Extension(e, ReadingBaseSize, StringLen) ?? Ansi(e.Slice(12 + StringLen, StringLen));
            var unit = Utf8Extension(e, ReadingBaseSize + StringLen, UnitLen) ?? Ansi(e.Slice(12 + 2 * StringLen, UnitLen));
            var value = BinaryPrimitives.ReadDoubleLittleEndian(e[(12 + 2 * StringLen + UnitLen)..]);

            var key = $"{device.Id:X}:{device.Instance:X}:{U32(e, 8):X}:{labelOrig}";
            var repeat = seen[key] = seen.GetValueOrDefault(key) + 1;
            if (repeat > 1) key += $"#{repeat}";

            sensors.Add(new SensorInfo
            {
                Key = key,
                DeviceOrig = device.Orig,
                Device = device.User,
                LabelOrig = labelOrig,
                Label = label.Length > 0 ? label : labelOrig,
                Unit = unit,
                Type = type <= (uint)ReadingType.Other ? (ReadingType)type : ReadingType.Other,
                Hardware = Classify(device.Orig),
            });
            values.Add(double.IsFinite(value) ? value : null);
        }
        return new Snapshot(PollTime(block), sensors, values);
    }

    public static HardwareKind Classify(string device)
    {
        bool Starts(params string[] options) => options.Any(o => device.StartsWith(o, StringComparison.OrdinalIgnoreCase));
        if (Starts("GPU", "dGPU", "iGPU")) return HardwareKind.Gpu;
        if (Starts("CPU")) return HardwareKind.Cpu;
        if (Starts("Memory", "DIMM", "DDR", "SPD", "System")) return HardwareKind.Memory;
        if (Starts("S.M.A.R.T.", "Drive", "NVMe", "SSD")) return HardwareKind.Drive;
        if (Starts("Network")) return HardwareKind.Network;
        if (Starts("PresentMon", "RTSS", "Windows", "UPS", "Battery")) return HardwareKind.Other;
        return HardwareKind.Board;
    }

    private static uint U32(ReadOnlySpan<byte> s, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(s[offset..]);

    private static ReadOnlySpan<byte> UntilNull(ReadOnlySpan<byte> s)
    {
        var end = s.IndexOf((byte)0);
        return end < 0 ? s : s[..end];
    }

    private static string Ansi(ReadOnlySpan<byte> s) => Encoding.Latin1.GetString(UntilNull(s)).Trim();

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    /// <summary>Versões novas acrescentam os textos em UTF-8 ao fim de cada elemento.</summary>
    private static string? Utf8Extension(ReadOnlySpan<byte> element, int offset, int length)
    {
        if (element.Length < offset + length) return null;
        var raw = UntilNull(element.Slice(offset, length));
        if (raw.IsEmpty) return null;
        try { return StrictUtf8.GetString(raw).Trim(); }
        catch (ArgumentException) { return null; }
    }

    private readonly struct Header(ReadOnlySpan<byte> b)
    {
        public readonly uint SensorOffset = U32(b, 20), SensorSize = U32(b, 24), SensorCount = U32(b, 28);
        public readonly uint ReadingOffset = U32(b, 32), ReadingSize = U32(b, 36), ReadingCount = U32(b, 40);
    }
}
