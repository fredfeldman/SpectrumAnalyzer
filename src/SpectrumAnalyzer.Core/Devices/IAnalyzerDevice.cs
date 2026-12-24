using SpectrumAnalyzer.Engine;

namespace SpectrumAnalyzer;

/// <summary>Something is wrong with a device. The message is for the user.</summary>
public sealed class DeviceException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A gain or attenuation that the user can set.</summary>
/// <param name="Format">Text for a value. Null shows dB.</param>
public sealed record GainControl(string Name, double Minimum, double Maximum, double Step, double Default, Func<double, string>? Format = null)
{
    public string TextOf(double value) => Format?.Invoke(value) ?? $"{value:0.#} dB";
}

/// <summary>
/// A source of traces: a radio with an FFT behind it, or an analyzer that sweeps by itself.
/// Setting gains and inputs works from any thread; it takes effect during the sweep.
/// </summary>
public interface IAnalyzerDevice : IDisposable
{
    string Name { get; }
    double MinHz { get; }
    double MaxHz { get; }
    /// <summary>"dBFS", or "dBm" for a device that measures absolute levels.</summary>
    string LevelUnit { get; }
    IReadOnlyList<GainControl> Gains { get; }
    /// <summary>Antenna inputs, or none when there is no choice.</summary>
    IReadOnlyList<string> Inputs { get; }
    /// <summary>Something the user should know, such as a slow USB port. Null when all is well.</summary>
    string? Notice => null;
    void SetGain(int index, double value);
    void SetInput(int index);
    /// <summary>Sweeps again and again until <paramref name="stop"/>. Blocks. Ends without an exception when stopped.</summary>
    void Run(AnalyzerSettings settings, Action<SweepFrame> sink, CancellationToken stop);
}

/// <summary>A radio that gives IQ samples. All members but the ring are used from one thread.</summary>
public interface IIqRadio : IDisposable
{
    string Name { get; }
    double MinHz { get; }
    double MaxHz { get; }
    /// <summary>Slowest first.</summary>
    IReadOnlyList<RateMode> Rates { get; }
    /// <summary>The best for wide sweeps.</summary>
    RateMode SweepRate { get; }
    IReadOnlyList<GainControl> Gains { get; }
    IReadOnlyList<string> Inputs { get; }
    SampleRing Ring { get; }
    string? Notice => null;
    void SetGain(int index, double value);
    void SetInput(int index);
    void Start(RateMode mode, double lo);
    /// <returns>The position in <see cref="Ring"/> from which samples are of the new frequency.</returns>
    long Tune(double lo);
    void Stop();
}

/// <summary>A radio whose own firmware sweeps.</summary>
public interface IFirmwareSweep
{
    /// <summary>Whether the firmware can do this. If not, the program tunes from hop to hop itself.</summary>
    bool CanSweep(AnalyzerSettings settings);
    void Sweep(AnalyzerSettings settings, Action<SweepFrame> sink, Action betweenBlocks, CancellationToken stop);
}
