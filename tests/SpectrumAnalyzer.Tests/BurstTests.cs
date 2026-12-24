using SpectrumAnalyzer.Devices;
using SpectrumAnalyzer.Engine;

namespace SpectrumAnalyzer.Tests;

public class BurstTests
{
    private const double Tick = 0.03;
    private static readonly DateTime Zero = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Traces of 1000 points of 1 kHz from 915 MHz, with noise as the peak detector shows it.</summary>
    private static List<Burst> Run(double seconds, Action<int, float[]> draw, BurstDetector? detector = null, int noiseOf = 20)
    {
        detector ??= new();
        var random = new Random(5);
        var found = new List<Burst>();
        for (int n = 1; n <= seconds / Tick; n++)
        {
            var levels = new float[1000];
            for (int i = 0; i < levels.Length; i++)
            {
                double top = 0;
                for (int k = 0; k < noiseOf; k++) top = Math.Max(top, -Math.Log(1 - random.NextDouble()));
                levels[i] = (float)(-90 + 10 * Math.Log10(top));
            }
            draw(n, levels);
            found.AddRange(detector.Add(new() { Levels = levels, StartHz = 915e6, StepHz = 1000, Rbw = 1000, SweepTime = TimeSpan.FromSeconds(Tick), Time = Zero.AddSeconds(n * Tick) }));
        }
        return found;
    }

    private static void Fill(float[] levels, int first, int last, float level)
    {
        for (int i = first; i <= last; i++) levels[i] = level;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(20)]
    public void Noise_has_no_bursts(int noiseOf) => Assert.Empty(Run(60, (_, _) => { }, noiseOf: noiseOf));

    [Fact]
    public void A_burst_has_its_time_frequency_width_and_level()
    {
        var burst = Assert.Single(Run(5, (n, l) => { if (n is >= 100 and < 104) Fill(l, 600, 649, -60); }));
        Assert.Equal(Zero.AddSeconds(99 * Tick), burst.Start, TimeSpan.FromMilliseconds(1));
        Assert.Equal(4 * Tick, burst.Length.TotalSeconds, 0.001);
        Assert.Equal(4, burst.Traces);
        Assert.Equal(915.625e6, burst.Center, 1500.0);
        Assert.InRange(burst.Width, 47e3, 52e3);
        Assert.Equal(-60, burst.Level, 0.01);
    }

    [Fact]
    public void Two_at_once_are_two_but_tones_near_each_other_are_one()
    {
        var found = Run(5, (n, l) =>
        {
            if (n != 100) return;
            foreach (int i in new[] { 200, 225, 250, 700 }) l[i] = -60;
        });
        Assert.Equal(2, found.Count);
        Assert.Equal([915.2255e6, 915.7005e6], found.Select(b => b.Center).Order());
    }

    [Fact]
    public void What_is_steady_is_no_burst_and_one_over_it_is()
    {
        var found = Run(20, (n, l) =>
        {
            Fill(l, 300, 320, -50);
            if (n > 200) Fill(l, 500, 510, -50); // stays
            if (n is 560 or 561) Fill(l, 300, 320, -30);
        });
        var burst = Assert.Single(found);
        Assert.Equal(-30, burst.Level, 0.01);
    }

    [Theory]
    [InlineData(-94)]
    [InlineData(-88)]
    [InlineData(-80)]
    [InlineData(-60)]
    public void A_click_over_all_of_the_span_is_no_burst_but_one_in_it_is(double click)
    {
        var random = new Random(9);
        var found = Run(30, (n, l) =>
        {
            if (n % 7 != 0) return;
            // One FFT of noise.
            for (int i = 0; i < l.Length; i++) l[i] = Math.Max(l[i], (float)(click + 10 * Math.Log10(-Math.Log(1 - random.NextDouble()))));
            if (n == 700) Fill(l, 400, 420, -30);
        });
        Assert.InRange(Assert.Single(found).Center, 915.40e6, 915.42e6);
    }

    [Fact]
    public void After_a_lasting_change_of_all_levels_it_finds_bursts_again()
    {
        var found = Run(10, (n, l) =>
        {
            if (n > 100) for (int i = 0; i < l.Length; i++) l[i] += 20;
            if (n == 250) Fill(l, 400, 420, -45);
        });
        Assert.Single(found);
    }

    [Fact]
    public void A_burst_while_it_learns_does_no_harm()
    {
        var found = Run(4, (n, l) => { if (n is 5 or 6 or 80) Fill(l, 400, 420, -60); });
        Assert.Single(found);
    }

    [Fact]
    public void Another_span_begins_again()
    {
        var detector = new BurstDetector();
        Run(2, (_, _) => { }, detector);
        Assert.True(detector.Ready);
        detector.Add(new() { Levels = new float[1000], StartHz = 1, StepHz = 1000, Rbw = 1000 });
        Assert.False(detector.Ready);
    }

    [Fact]
    public void Groups_tell_senders_apart_and_find_their_period()
    {
        var groups = new BurstGroups();
        var random = new Random(3);
        for (int i = 0; i < 12; i++)
        {
            if (i != 6) groups.Add(Make(4.5 * i + 0.03 * random.NextDouble(), 915.9e6, 2e3), out _); // one is missing
            groups.Add(Make(50 * random.NextDouble(), 915.6e6, 100e3), out _);
            groups.Add(Make(1.1 * i, 915.9e6, 60e3), out _); // same place, but wider
        }
        Assert.Equal(3, groups.All.Count);
        Assert.Equal(4.5, groups.All[0].Period!.Value.TotalSeconds, 0.01);
        Assert.Null(groups.All[1].Period);
        Assert.Equal(1.1, groups.All[2].Period!.Value.TotalSeconds, 0.01);
        Assert.Equal(11, groups.All[0].Count);

        static Burst Make(double at, double center, double width) => new(Zero.AddSeconds(at), TimeSpan.FromMilliseconds(30), 1, center, width, -60, 1000);
    }

    [Fact]
    public void Times_by_chance_seldom_look_regular()
    {
        var random = new Random(7);
        int regular = 0;
        for (int run = 0; run < 1000; run++)
        {
            double at = 0;
            var starts = Enumerable.Range(0, 7 + run % 30).Select(_ => Zero.AddSeconds(at -= 5 * Math.Log(1 - random.NextDouble()))).ToList();
            if (BurstGroup.PeriodOf(starts, TimeSpan.FromMilliseconds(30)) is not null) regular++;
        }
        Assert.InRange(regular, 0, 20);
    }

    [Fact]
    public void The_simulated_radio_has_bursts_that_are_found()
    {
        using var device = new IqAnalyzer(new SimulatedRadio([new(915.6e6, -30, 100e3) { Every = 0.7, For = 0.06 }]));
        using var stop = new CancellationTokenSource(4000);
        var detector = new BurstDetector();
        var found = new List<Burst>();
        device.Run(new(915e6, 916e6), f => found.AddRange(detector.Add(f)), stop.Token);
        Assert.InRange(found.Count, 3, 6);
        Assert.All(found, b => Assert.InRange(b.Center, 915.58e6, 915.62e6));
        Assert.All(found, b => Assert.InRange(b.Width, 80e3, 120e3));
        Assert.All(found, b => Assert.InRange(b.Length.TotalMilliseconds, 50, 200));
    }

    [Fact]
    public void Csv_has_a_line_for_each()
    {
        var text = new StringWriter();
        BurstGroups.WriteCsv(text, [new(Zero, TimeSpan.FromMilliseconds(30), 1, 915.5e6, 2000, -60.5, 1000)], "dBFS");
        Assert.Equal("2026-01-01 00:00:00.000,915500000,2000,30,1,-60.5", text.ToString().Split(Environment.NewLine)[1]);
    }
}
