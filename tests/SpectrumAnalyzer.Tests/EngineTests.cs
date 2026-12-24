using RadioLibrary.Dsp;
using SpectrumAnalyzer.Devices;
using SpectrumAnalyzer.Engine;

namespace SpectrumAnalyzer.Tests;

public class EngineTests
{
    private static SweepFrame Sweep(AnalyzerSettings settings, int frames = 1, params SimulatedRadio.Signal[] signals)
    {
        using var device = new IqAnalyzer(new SimulatedRadio(signals, paced: false));
        using var stop = new CancellationTokenSource(30000);
        SweepFrame? last = null;
        device.Run(settings, f => { if (f.Complete) { last = f; if (--frames == 0) stop.Cancel(); } }, stop.Token);
        return last ?? throw new TimeoutException();
    }

    [Theory]
    [InlineData(99.8e6, 100.4e6)] // one tuning
    [InlineData(90e6, 190e6)]     // many
    [InlineData(1e6, 1000e6)]
    public void Carriers_are_at_their_frequency_and_level(double start, double stop)
    {
        double near = start + (stop - start) * 0.3, far = start + (stop - start) * 0.77;
        var f = Sweep(new(start, stop, Window: FftWindow.FlatTop), 2, new(near, -30), new(far, -50));
        int a = Measure.Peak(f), b = Measure.Peak(f, far - (stop - start) / 10);
        Assert.InRange(f.FrequencyAt(a), near - f.Rbw, near + f.Rbw);
        Assert.InRange(f.FrequencyAt(b), far - f.Rbw, far + f.Rbw);
        Assert.Equal(-30, f.Levels[a], 0.6);
        Assert.Equal(-50, f.Levels[b], 0.6);
        Assert.DoesNotContain(f.Levels, float.IsNaN);
    }

    [Fact]
    public void The_spike_of_the_receiver_does_not_show_in_a_sweep()
    {
        // The simulated spike is at -47 dBFS, far over the noise.
        var f = Sweep(new(200e6, 300e6), 2);
        Assert.True(f.Levels.Max() < -70, $"{f.Levels.Max()} dB");
        var full = Sweep(new(200e6, 212e6, FullBandwidth: true), 1);
        Assert.Equal(206e6, full.FrequencyAt(Measure.Peak(full)), full.Rbw);
    }

    [Fact]
    public void Channel_power_is_that_of_the_signal_and_occupied_bandwidth_its_width()
    {
        var f = Sweep(new(100e6, 102e6, 3e3, Detector: TraceDetector.Average), 8, new SimulatedRadio.Signal(101e6, -40, 200e3));
        var channel = Measure.Channel(f, 100.7e6, 101.3e6)!;
        Assert.Equal(-40, channel.Power, 0.7);
        Assert.InRange(channel.Occupied, 170e3, 215e3);
    }

    [Fact]
    public void Noise_density_does_not_depend_on_the_resolution()
    {
        double Density(double rbw) => Measure.Channel(Sweep(new(100e6, 102e6, rbw, Detector: TraceDetector.Average), 5), 100.5e6, 101.5e6)!.Density;
        Assert.Equal(Density(2e3), Density(30e3), 0.7);
    }

    [Fact]
    public void An_overload_is_told()
    {
        Assert.True(Sweep(new(100e6, 100.4e6), 1, new SimulatedRadio.Signal(100.2e6, 3)).Overload);
        Assert.False(Sweep(new(100e6, 100.4e6), 1, new SimulatedRadio.Signal(100.2e6, -10)).Overload);
    }

    [Fact]
    public void A_reader_that_is_late_gets_one_unbroken_piece()
    {
        var ring = new SampleRing(1024);
        var block = new float[200];
        int n = 0;
        for (int b = 0; b < 50; b++)
        {
            for (int i = 0; i < 100; i++) (block[2 * i], block[2 * i + 1]) = (n, -n++);
            ring.Write(block);
        }
        var got = new float[512];
        long end = ring.Read(got, 10, default);
        Assert.Equal(5000, end);
        for (int i = 0; i < 256; i++) Assert.Equal((5000 - 256 + i, -(5000 - 256 + i)), (got[2 * i], got[2 * i + 1]));
    }

    [Fact]
    public void A_radio_that_goes_away_is_an_error_and_not_a_wait_for_ever()
    {
        var ring = new SampleRing(1024);
        Assert.Throws<DeviceException>(() => ring.Read(new float[2], 0, default, timeoutMs: 100));
        ring.Fail("gone");
        Assert.Equal("gone", Assert.Throws<DeviceException>(() => ring.Read(new float[2], 0, default)).Message);
    }

    [Fact]
    public void A_session_changes_settings_stops_after_a_single_sweep_and_starts_again()
    {
        using var session = new AnalyzerSession(new IqAnalyzer(new SimulatedRadio([], paced: false)));
        using var finished = new AutoResetEvent(false);
        using var second = new AutoResetEvent(false);
        int frames = 0;
        session.FrameReady += f => { Interlocked.Increment(ref frames); if (f.StartHz == 200e6) second.Set(); };
        session.Finished += () => finished.Set();
        session.Start(new(100e6, 101e6));
        session.Start(new(200e6, 201e6));
        Assert.True(second.WaitOne(10000));
        session.Start(new(100e6, 150e6), single: true);
        Assert.True(finished.WaitOne(10000));
        int now = frames;
        Thread.Sleep(200);
        Assert.Equal(now, frames);
        session.Start(new(200e6, 201e6), single: true);
        Assert.True(finished.WaitOne(10000));
    }

    [Fact]
    public void An_error_of_the_device_reaches_the_session()
    {
        using var session = new AnalyzerSession(new IqAnalyzer(new SimulatedRadio([], paced: false)));
        using var failed = new AutoResetEvent(false);
        session.Failed += _ => failed.Set();
        session.Start(new(2e6, 1e6));
        Assert.True(failed.WaitOne(5000));
    }
}
