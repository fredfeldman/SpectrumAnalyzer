using RadioLibrary.Dsp;

namespace SpectrumAnalyzer.Engine;

/// <summary>How several measured values become one point of the trace.</summary>
public enum TraceDetector
{
    /// <summary>The strongest. Never hides a narrow signal, but shows noise several dB high.</summary>
    Peak,
    /// <summary>The mean power. Right for noise and channel power.</summary>
    Average,
    /// <summary>One of them.</summary>
    Sample,
}

/// <summary>What to measure. Frequencies are in Hz.</summary>
/// <param name="Rbw">Resolution bandwidth. 0 chooses one for the span.</param>
/// <param name="FullBandwidth">Uses all the bandwidth of the radio before it starts to hop. Gapless, but the DC spike of the radio shows.</param>
public sealed record AnalyzerSettings(
    double Start,
    double Stop,
    double Rbw = 0,
    FftWindow Window = FftWindow.BlackmanHarris,
    TraceDetector Detector = TraceDetector.Peak,
    bool FullBandwidth = false)
{
    public double Span => Stop - Start;
    public double Center => (Start + Stop) / 2;
}

/// <summary>One trace. Point <c>i</c> covers <c>StartHz + i * StepHz</c> to one step more.</summary>
public sealed record SweepFrame
{
    /// <summary>In dB. NaN where nothing was measured yet.</summary>
    public required float[] Levels { get; init; }
    public required double StartHz { get; init; }
    public required double StepHz { get; init; }
    /// <summary>The noise bandwidth really used, in Hz.</summary>
    public required double Rbw { get; init; }
    /// <summary>False for a look at a sweep that is still on its way.</summary>
    public bool Complete { get; init; } = true;
    /// <summary>The time from one trace to the next.</summary>
    public TimeSpan SweepTime { get; init; }
    /// <summary>The radio looked at all of the span all the time, so nothing short was missed.</summary>
    public bool Gapless { get; init; }
    /// <summary>The computer was too slow for the radio, so samples of this trace are gone.</summary>
    public bool Lost { get; init; }
    /// <summary>The converter of the radio was at its limit, so there may be signals that do not exist.</summary>
    public bool Overload { get; init; }
    /// <summary>For people: "Real time, 20 MS/s", "Firmware sweep".</summary>
    public string Method { get; init; } = "";
    public DateTime Time { get; init; } = DateTime.UtcNow;

    public double StopHz => StartHz + Levels.Length * StepHz;
    public double FrequencyAt(int index) => StartHz + (index + 0.5) * StepHz;
    public int IndexOf(double hz) => (int)Math.Clamp(Math.Floor((hz - StartHz) / StepHz), 0, Levels.Length - 1);
}
