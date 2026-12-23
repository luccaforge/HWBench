using System.Buffers.Binary;
using System.Text;
using HWBench.Core;

namespace HWBench.Tests;

internal sealed record RawReading(uint Type, uint Device, uint Id, string Label, string Unit, double Value, string? User = null);

/// <summary>Monta um bloco igual ao que o HWiNFO publica (hwisenssm2.h).</summary>
internal static class HwinfoBlock
{
    public static byte[] Build((uint Id, uint Inst, string Name)[] devices, RawReading[] readings,
        long poll = 1000, string signature = "HWiS", bool utf8 = false, int extra = 0)
    {
        int ds = 264 + (utf8 ? 128 : 0) + extra, rs = 316 + (utf8 ? 144 : 0) + extra;
        const int offset = 44;
        var b = new byte[offset + ds * devices.Length + rs * readings.Length];
        Encoding.ASCII.GetBytes(signature).CopyTo(b, 0);
        U32(b, 4, 1);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(12), poll);
        U32(b, 20, offset); U32(b, 24, (uint)ds); U32(b, 28, (uint)devices.Length);
        U32(b, 32, (uint)(offset + ds * devices.Length)); U32(b, 36, (uint)rs); U32(b, 40, (uint)readings.Length);
        for (var i = 0; i < devices.Length; i++)
        {
            var o = offset + ds * i;
            U32(b, o, devices[i].Id); U32(b, o + 4, devices[i].Inst);
            Text(b, o + 8, devices[i].Name); Text(b, o + 136, devices[i].Name);
            if (utf8) Utf8(b, o + 264, devices[i].Name);
        }
        for (var i = 0; i < readings.Length; i++)
        {
            var r = readings[i];
            var o = offset + ds * devices.Length + rs * i;
            U32(b, o, r.Type); U32(b, o + 4, r.Device); U32(b, o + 8, r.Id);
            Text(b, o + 12, r.Label); Text(b, o + 140, r.User ?? r.Label); Text(b, o + 268, r.Unit);
            BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(o + 284), r.Value);
            if (utf8) { Utf8(b, o + 316, r.User ?? r.Label); Utf8(b, o + 444, r.Unit); }
        }
        return b;
    }

    private static void U32(byte[] b, int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o), v);
    private static void Text(byte[] b, int o, string s) => Encoding.Latin1.GetBytes(s).CopyTo(b, o);
    private static void Utf8(byte[] b, int o, string s) => Encoding.UTF8.GetBytes(s).CopyTo(b, o);
}

internal static class Make
{
    public static SensorInfo Sensor(string label, ReadingType type = ReadingType.Temp, string unit = "°C",
        HardwareKind hw = HardwareKind.Gpu, string? key = null, string? device = null) => new()
    {
        Key = key ?? $"{hw}:{type}:{label}", DeviceOrig = device ?? hw.ToString(), Device = device ?? hw.ToString(),
        LabelOrig = label, Label = label, Unit = unit, Type = type, Hardware = hw,
    };

    public static Snapshot Snap(long poll, params (SensorInfo Info, double? Value)[] items) =>
        new(poll, items.Select(i => i.Info).ToArray(), items.Select(i => i.Value).ToArray());

    public static Session Session(double? ambient, double duration, params (SensorInfo Info, double? Value)[] items)
    {
        var r = new Recorder(SessionStore.NewId(DateTimeOffset.Now), "teste", "", ambient, DateTimeOffset.Now);
        r.Add(0, Snap(1, items));
        r.Add(2, Snap(2, items));
        return r.Build(duration, false);
    }
}

internal sealed class FakeSource : ISensorSource
{
    public ReadResult Next = new(SourceState.HwinfoNotRunning);
    public ReadResult Read() => Next;
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("hwbench-test-").FullName;
    public void Dispose() => Directory.Delete(Path, recursive: true);
}
