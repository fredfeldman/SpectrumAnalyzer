using SpectrumAnalyzer.Engine;

namespace SpectrumAnalyzer.Tests;

public class MeasureTests
{
    private static SweepFrame Frame(params float[] levels) => new() { Levels = levels, StartHz = 1000, StepHz = 10, Rbw = 10 };

    [Fact]
    public void Peaks_are_apart_by_a_valley_and_come_strongest_first()
    {
        var f = Frame(-90, -90, -50, -52, -49, -90, -90, -30, -90, -85, -90);
        Assert.Equal([7, 4], Measure.Peaks(f));
    }

    [Fact]
    public void Gaps_are_skipped()
    {
        var f = Frame(float.NaN, -90, -40, -90, float.NaN);
        Assert.Equal(2, Measure.Peak(f));
        Assert.Equal([2], Measure.Peaks(f));
        Assert.Equal(-1, Measure.Peak(Frame(float.NaN)));
    }

    [Fact]
    public void An_average_is_of_power_and_begins_again_with_another_span()
    {
        var average = new TraceAverage { Count = 4 };
        average.Add(Frame(-10));
        Assert.Equal(-6.99, average.Add(Frame(-5.23f)).Levels[0], 0.1); // of 0.1 and 0.3
        Assert.Equal(-20, average.Add(Frame(-20) with { StartHz = 5 }).Levels[0], 0.001);
    }

    [Fact]
    public void Csv_has_a_decimal_point_in_every_language()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new("de-DE");
            var text = new StringWriter();
            Measure.WriteCsv(text, Frame(-90.5f, float.NaN), "dBm");
            Assert.Equal(["Frequency (Hz),Level (dBm)", "1005,-90.50", "1015,"], text.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void The_trace_keeps_old_levels_until_there_are_new_ones()
    {
        var trace = new TraceBuilder(0, 40, 4, TraceDetector.Peak);
        double[] power = [1, 1, 1, 1];
        trace.Add(power, 20, 40, new Segment(0, 40));
        trace.Restart();
        double[] weak = [0.1, 0.1, 0.1, 0.1];
        trace.Add(weak, 20, 40, new Segment(0, 20));
        Assert.Equal([-10, -10, 0, 0], trace.ToLevels().Select(v => (int)Math.Round(v)));
    }
}
