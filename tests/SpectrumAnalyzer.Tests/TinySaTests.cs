using System.Text;
using SpectrumAnalyzer.Devices;
using SpectrumAnalyzer.Engine;

namespace SpectrumAnalyzer.Tests;

/// <summary>Answers as the shell of the firmware does: an echo, the reply, and a prompt.</summary>
internal sealed class FakeTinySa(string version, int zero) : ITinySaLink
{
    private readonly Queue<byte> _out = new();
    private readonly StringBuilder _line = new();
    private (long Start, double Step, int Points, int At)? _scan;
    public List<string> Commands { get; } = [];
    public double Carrier { get; set; } = 2.4e9;
    /// <summary>Points for each read. A slow device gives few.</summary>
    public int PointsPerRead { get; set; } = 500;
    public bool Disposed { get; private set; }

    public void Write(string text)
    {
        foreach (char c in text)
        {
            if (c != '\r') { _line.Append(c); continue; }
            Execute(_line.ToString());
            _line.Clear();
        }
    }

    private void Execute(string line)
    {
        Commands.Add(line);
        if (line == "abort" && _scan is not null) { _scan = null; Say("}ch> "); }
        Say(line + "\r\n");
        var words = line.Split(' ');
        switch (words[0])
        {
            case "version": Say(version + "\r\n"); break;
            case "zero": Say($"usage: zero {{level}}\r\n{zero}dBm\r\n"); break;
            case "scanraw":
                long start = long.Parse(words[1]);
                int points = int.Parse(words[3]);
                _scan = (start, (long.Parse(words[2]) - start) / points, points, 0);
                Say("{");
                return;
        }
        Say("ch> ");
    }

    private void Say(string text) { foreach (byte b in Encoding.ASCII.GetBytes(text)) _out.Enqueue(b); }

    public int Read(byte[] buffer)
    {
        if (_out.Count == 0 && _scan is { } s)
        {
            for (int n = 0; n < PointsPerRead && s.At < s.Points; n++, s.At++)
            {
                double dbm = Math.Abs(s.Start + s.Step * s.At - Carrier) <= s.Step / 2 ? -35.5 : -100.25;
                int raw = (int)((dbm + zero) * 32);
                _out.Enqueue((byte)'x');
                _out.Enqueue((byte)raw);
                _out.Enqueue((byte)(raw >> 8));
            }
            _scan = s;
            if (s.At == s.Points) { _scan = null; Say("}ch> "); }
        }
        int count = Math.Min(7, Math.Min(buffer.Length, _out.Count)); // odd pieces, as USB may cut anywhere
        if (_out.Count > 64) count = Math.Min(buffer.Length, _out.Count);
        for (int i = 0; i < count; i++) buffer[i] = _out.Dequeue();
        if (count == 0) Thread.Sleep(5);
        return count;
    }

    public void Dispose() => Disposed = true;
}

public class TinySaTests
{
    private const string Ultra = "tinySA4_v1.4-321-gabcdef\r\nHW Version:V0.5.4 max2871";

    [Theory]
    [InlineData(174)]
    [InlineData(150)] // changed by the user with "zero"
    public void Levels_come_in_dbm_at_their_frequency(int zero)
    {
        var fake = new FakeTinySa(Ultra, zero);
        using var device = new TinySa(fake);
        Assert.Equal(("tinySA Ultra", 7.3e9, "dBm"), (device.Name, device.MaxHz, device.LevelUnit));
        using var stop = new CancellationTokenSource(10000);
        SweepFrame? frame = null;
        device.Run(new(2.3e9, 2.5e9), f => { if (f.Complete) { frame = f; stop.Cancel(); } }, stop.Token);
        int peak = Measure.Peak(frame!);
        Assert.Equal(-35.5, frame!.Levels[peak], 0.05);
        Assert.Equal(2.4e9, frame.FrequencyAt(peak), frame.StepHz);
        Assert.Equal(-100.25, frame.Levels[0], 0.05);
        Assert.Contains("ultra on", fake.Commands);
        Assert.Equal("resume", fake.Commands[^1]);
    }

    [Fact]
    public void A_scan_can_be_stopped_and_the_next_one_works()
    {
        var fake = new FakeTinySa(Ultra, 174) { PointsPerRead = 1 };
        using var device = new TinySa(fake);
        using (var stop = new CancellationTokenSource(300)) device.Run(new(1e9, 6e9, 3e6), _ => { }, stop.Token);
        Assert.Contains("abort", fake.Commands);
        fake.PointsPerRead = 500;
        using var next = new CancellationTokenSource(10000);
        int frames = 0;
        device.SetGain(0, 10);
        device.Run(new(2.3e9, 2.5e9), f => { if (f.Complete && ++frames == 2) next.Cancel(); }, next.Token);
        Assert.Equal(2, frames);
        Assert.Contains("attenuate 10", fake.Commands);
    }

    [Fact]
    public void Another_device_with_the_same_usb_id_is_refused_and_closed()
    {
        var fake = new FakeTinySa("NanoVNA-H v1.2", 0);
        Assert.Throws<DeviceException>(() => new TinySa(fake));
        Assert.True(fake.Disposed);
    }

    [Fact]
    public void The_first_model_has_its_own_range_and_offset()
    {
        using var device = new TinySa(new FakeTinySa("tinySA_v1.4-100", 128));
        Assert.Equal(("tinySA", 350e6, 1), (device.Name, device.MaxHz, device.Gains.Count));
    }

    [Theory]
    [InlineData(5.2e9, 0)]
    [InlineData(5.2e9, 1000)]
    [InlineData(20e6, 0)]
    [InlineData(100e3, 200)]
    public void Points_are_never_further_apart_than_the_filter_is_wide(double span, double rbw)
    {
        var (khz, points) = TinySa.PlanFor(new(100e6, 100e6 + span, rbw), true);
        Assert.True(span / points <= khz * 1e3);
    }
}
