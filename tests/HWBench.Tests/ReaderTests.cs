using System.IO.MemoryMappedFiles;
using HWBench.Core;

namespace HWBench.Tests;

public class ReaderTests
{
    private static readonly (uint, uint, string)[] Devices = [(0xA0, 0, "GPU [#0]: AMD Radeon RX 7600"), (0xB0, 1, "CPU [#0]: Intel Core i5-12400F")];
    private static readonly RawReading[] Readings =
    [
        new(1, 0, 10, "GPU Temperature", "°C", 61.5, "Minha GPU"),
        new(5, 0, 11, "Total Board Power (TBP)", "W", 150),
        new(1, 1, 10, "CPU Package", "°C", 55),
    ];

    [Theory]
    [InlineData(false, 0, "HWiS")]
    [InlineData(true, 0, "HWiS")]
    [InlineData(true, 64, "SiWH")]
    public void Le_todos_os_formatos(bool utf8, int extra, string signature)
    {
        var s = HwinfoParser.Parse(HwinfoBlock.Build(Devices, Readings, 777, signature, utf8, extra))!;
        Assert.Equal(777, s.PollTime);
        Assert.Equal([61.5, 150.0, 55.0], s.Values.Select(v => v!.Value));
        Assert.Equal(["Minha GPU", "Total Board Power (TBP)", "CPU Package"], s.Sensors.Select(x => x.Label));
        Assert.Equal("GPU Temperature", s.Sensors[0].LabelOrig);
        Assert.Equal("°C", s.Sensors[0].Unit);
        Assert.Equal(ReadingType.Power, s.Sensors[1].Type);
        Assert.Equal([HardwareKind.Gpu, HardwareKind.Gpu, HardwareKind.Cpu], s.Sensors.Select(x => x.Hardware));
    }

    [Fact]
    public void Recusa_blocos_invalidos()
    {
        var ok = HwinfoBlock.Build(Devices, Readings);
        Assert.Null(HwinfoParser.Parse(HwinfoBlock.Build(Devices, Readings, signature: "DEAD")));
        Assert.Null(HwinfoParser.Parse(ok.AsSpan(0, ok.Length - 1)));
        Assert.Null(HwinfoParser.Parse(ok.AsSpan(0, 20)));
        ok[40] = ok[41] = ok[42] = 0xFF;
        Assert.Null(HwinfoParser.Parse(ok));
    }

    [Fact]
    public void Chaves_repetidas_continuam_unicas_e_valor_invalido_vira_nulo()
    {
        RawReading r = new(1, 0, 10, "Igual", "°C", double.NaN);
        var s = HwinfoParser.Parse(HwinfoBlock.Build(Devices, [r, r, new(1, 99, 1, "Sem dispositivo", "", 1)]))!;
        Assert.Equal(2, s.Sensors.Select(x => x.Key).Distinct().Count());
        Assert.All(s.Values, v => Assert.Null(v));
    }

    [Fact]
    public async Task Le_de_uma_memoria_compartilhada_de_verdade()
    {
        var name = @"Local\HWBENCH_TEST_" + Guid.NewGuid().ToString("N");
        var reader = new HwinfoReader(name, name + "_MUTEX");
        Assert.NotEqual(SourceState.Connected, reader.Read().State);

        var block = HwinfoBlock.Build(Devices, Readings, utf8: true);
        using (var map = MemoryMappedFile.CreateNew(name, block.Length))
        using (var mutex = new Mutex(false, name + "_MUTEX"))
        {
            using (var v = map.CreateViewAccessor()) v.WriteArray(0, block, 0, block.Length);
            for (var i = 0; i < 3; i++)
            {
                var r = reader.Read();
                Assert.Equal(SourceState.Connected, r.State);
                Assert.Equal(3, r.Snapshot!.Sensors.Count);
            }
            // O leitor precisa ter devolvido o mutex.
            Assert.True(await Task.Run(() => { var got = mutex.WaitOne(0); if (got) mutex.ReleaseMutex(); return got; }));
        }
        Assert.NotEqual(SourceState.Connected, reader.Read().State);
    }

    [Theory]
    [InlineData(HwinfoProcess.Status.NotRunning, SourceState.HwinfoNotRunning)]
    [InlineData(HwinfoProcess.Status.OptionOff, SourceState.SharedMemoryOff)]
    [InlineData(HwinfoProcess.Status.OptionSaved, SourceState.RestartNeeded)]
    public void Explica_por_que_nao_ha_leitura(HwinfoProcess.Status status, SourceState expected) =>
        Assert.Equal(expected, new HwinfoReader(@"Local\NAO_EXISTE_" + Guid.NewGuid().ToString("N"), "x", () => status).Read().State);

    [Fact]
    public void Le_a_opcao_no_ini()
    {
        Assert.True(HwinfoProcess.HasOption(["[Settings]", "SensorsOnly=1", "SensorsSM=1"]));
        Assert.False(HwinfoProcess.HasOption(["[Settings]", "SensorsSM=0"]));
        Assert.False(HwinfoProcess.HasOption(["SensorsOnly=1"]));
    }

    [Fact]
    public void Encontra_os_sensores_principais()
    {
        SensorInfo[] sensors =
        [
            Make.Sensor("GPU Memory Junction Temperature"), Make.Sensor("GPU Temperature"), Make.Sensor("GPU Hot Spot Temperature"),
            Make.Sensor("Core 0 Distance to TjMAX", hw: HardwareKind.Cpu), Make.Sensor("Core 0", hw: HardwareKind.Cpu),
            Make.Sensor("CPU", ReadingType.Fan, "RPM", HardwareKind.Board), Make.Sensor("GPU Fan", ReadingType.Fan, "RPM"),
        ];
        var m = KeyMetrics.Find(sensors);
        Assert.Equal(1, m["gpuTemp"]);
        Assert.Equal(2, m["gpuHotspot"]);
        Assert.Equal(0, m["gpuMemTemp"]);
        Assert.Equal(4, m["cpuTemp"]); // nunca a distância até o limite
        Assert.Equal(5, m["cpuFan"]);
        Assert.Equal(6, m["gpuFan"]);
        Assert.False(m.ContainsKey("gpuPower"));
    }

    [Theory]
    [InlineData("GPU [#0]: Intel UHD Graphics 770", "GPU [#1]: NVIDIA GeForce RTX 4060")] // sem rótulo, vale a mais completa
    [InlineData("iGPU [#0]: AMD Radeon Graphics", "dGPU [#1]: AMD Radeon RX 7600")]
    public void Com_duas_gpus_tira_todas_as_medidas_da_dedicada(string integrated, string dedicated)
    {
        SensorInfo Of(string device, string label, ReadingType type = ReadingType.Temp) => Make.Sensor(label, type, key: device + label, device: device);
        SensorInfo[] sensors =
        [
            Of(integrated, "GPU Temperature"), Of(integrated, "GPU Clock", ReadingType.Clock), Of(integrated, "GPU D3D Usage", ReadingType.Usage),
            Of(dedicated, "GPU Temperature"), Of(dedicated, "GPU Hot Spot Temperature"), Of(dedicated, "GPU Power", ReadingType.Power),
            Of(dedicated + ": extra", "GPU Clock", ReadingType.Clock),
        ];
        var m = KeyMetrics.Find(sensors);
        Assert.Equal((3, 4, 5, 6), (m["gpuTemp"], m["gpuHotspot"], m["gpuPower"], m["gpuClock"]));
        Assert.False(m.ContainsKey("gpuUsage")); // melhor faltar do que mostrar a da outra GPU
    }

    [Fact]
    public void Dedicada_vale_mesmo_informando_menos()
    {
        var m = KeyMetrics.Find([
            Make.Sensor("GPU Temperature", device: "iGPU [#0]: A"), Make.Sensor("GPU Hot Spot Temperature", device: "iGPU [#0]: A"),
            Make.Sensor("GPU Temperature", device: "dGPU [#1]: B")]);
        Assert.Equal(2, m["gpuTemp"]);
        Assert.False(m.ContainsKey("gpuHotspot"));
    }
}
