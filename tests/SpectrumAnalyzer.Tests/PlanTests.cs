using RadioLibrary.Dsp;
using SpectrumAnalyzer.Engine;

namespace SpectrumAnalyzer.Tests;

public class PlanTests
{
    private static readonly RateMode[] Rates = [new(2e6, 0.75e6), new(8e6, 3e6), new(20e6, 7.5e6)];

    private static SweepPlan Plan(double start, double stop, double rbw = 0, bool full = false) =>
        SweepPlan.Create(new AnalyzerSettings(start, stop, rbw, FullBandwidth: full), Rates, Rates[2], 1e6, 6e9);

    [Theory]
    [InlineData(1e6, 6e9)]
    [InlineData(88e6, 108e6)]
    [InlineData(2.4e9, 2.5e9)]
    [InlineData(5.9e9, 6e9)]
    [InlineData(100e6, 107.7e6)]
    public void A_sweep_covers_every_frequency_once_and_never_uses_the_middle(double start, double stop)
    {
        var plan = Plan(start, stop);
        var kept = plan.Hops.SelectMany(h => h.Keep.Select(k => (h.Lo, k.Start, k.Stop))).OrderBy(k => k.Start).ToList();
        Assert.Equal(start, kept[0].Start, 1.0);
        Assert.Equal(stop, kept[^1].Stop, 1.0);
        for (int i = 1; i < kept.Count; i++) Assert.Equal(kept[i - 1].Stop, kept[i].Start, 1.0);
        Assert.All(kept, k =>
        {
            Assert.InRange(k.Lo, 1e6, 6e9);
            Assert.True(k.Start - k.Lo >= -plan.Mode.Rate / 2 && k.Stop - k.Lo <= plan.Mode.Rate / 2);
            Assert.False(k.Start < k.Lo + plan.Mode.DcHalf - 1 && k.Stop > k.Lo - plan.Mode.DcHalf + 1);
        });
    }

    [Fact]
    public void A_narrow_span_takes_one_tuning_beside_it_at_the_slowest_rate()
    {
        var plan = Plan(100e6, 100.5e6);
        Assert.True(plan.IsRealTime);
        Assert.Equal(2e6, plan.Mode.Rate);
        Assert.True(plan.Hops[0].Lo < 100e6);
    }

    [Fact]
    public void At_the_bottom_of_its_range_the_radio_is_tuned_above_the_span() => Assert.True(Plan(1e6, 1.5e6).Hops[0].Lo > 1.5e6);

    [Fact]
    public void Full_bandwidth_needs_one_tuning_where_a_clean_trace_needs_several()
    {
        Assert.False(Plan(100e6, 114e6).IsRealTime);
        Assert.True(Plan(100e6, 114e6, full: true).IsRealTime);
        Assert.False(Plan(100e6, 116e6, full: true).IsRealTime);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(3000)]
    [InlineData(100e3)]
    public void The_resolution_is_at_least_as_fine_as_asked(double rbw)
    {
        var plan = Plan(100e6, 100.5e6, rbw);
        Assert.True(plan.Rbw <= rbw);
        Assert.True(plan.Rbw > rbw / 2.01 || plan.FftSize == SweepPlan.MinFft);
    }

    [Fact]
    public void The_noise_bandwidth_of_windows_is_that_of_the_books()
    {
        Assert.Equal(1.0, SweepPlan.NoiseBandwidth(FftWindow.Rectangular), 0.01);
        Assert.Equal(1.5, SweepPlan.NoiseBandwidth(FftWindow.Hann), 0.01);
        Assert.Equal(2.0, SweepPlan.NoiseBandwidth(FftWindow.BlackmanHarris), 0.01);
        Assert.Equal(3.77, SweepPlan.NoiseBandwidth(FftWindow.FlatTop), 0.01);
    }

    [Fact]
    public void A_span_that_ends_before_it_starts_is_refused() => Assert.Throws<ArgumentException>(() => Plan(2e6, 1e6));
}
