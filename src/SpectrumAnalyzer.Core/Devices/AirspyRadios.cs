using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SpectrumAnalyzer.Engine;
using SpectrumAnalyzer.Native;
using static SpectrumAnalyzer.Native.AirspyCommon;

namespace SpectrumAnalyzer.Devices;

/// <summary>What Airspy R2, Mini and HF+ have in common: their libraries are much alike.</summary>
public abstract unsafe class AirspyBase : IIqRadio
{
    /// <summary>In seconds after a retune, for the synthesizer and the filters.</summary>
    private readonly double _settleTime;
    private readonly float _scale;
    private readonly uint[] _libraryRates;
    private readonly double[] _values;
    private GCHandle _self;
    private float[] _floats = [];
    private volatile int _block;
    private bool _streaming;
    private double _rate;

    private protected AirspyBase(nint device, uint[] rates, IReadOnlyList<GainControl> gains, float scale, double settleTime, int block)
    {
        Handle = device;
        _libraryRates = rates;
        (_scale, _settleTime, _block) = (scale, settleTime, block);
        Rates = [.. rates.Order().Select(r => new RateMode(r, r * 0.4))];
        Gains = gains;
        _values = [.. gains.Select(g => g.Default)];
        _self = GCHandle.Alloc(this);
    }

    private protected nint Handle { get; private set; }

    public abstract string Name { get; }
    public abstract double MinHz { get; }
    public abstract double MaxHz { get; }
    public virtual string? Notice => null;
    public IReadOnlyList<RateMode> Rates { get; }
    public RateMode SweepRate => Rates[^1];
    public IReadOnlyList<GainControl> Gains { get; }
    public IReadOnlyList<string> Inputs => [];
    public SampleRing Ring { get; } = new();

    public void SetInput(int index) { }

    public void SetGain(int index, double value)
    {
        _values[index] = value;
        ApplyGain(index, _values);
    }

    private protected abstract void ApplyGain(int index, double[] values);
    private protected abstract int SetRate(uint index);
    private protected abstract int SetFrequency(uint hz);
    private protected abstract int StartStream(delegate* unmanaged[Cdecl]<Transfer*, int> callback, nint context);
    private protected abstract void StopStream();
    private protected abstract void CloseDevice();

    public void Start(RateMode mode, double lo)
    {
        _rate = mode.Rate;
        Check(SetRate((uint)Array.IndexOf(_libraryRates, (uint)mode.Rate)), "setting the sample rate");
        Check(StartStream(&OnSamples, GCHandle.ToIntPtr(_self)), "starting to receive");
        _streaming = true;
        try
        {
            Check(SetFrequency((uint)lo), "tuning");
            for (int i = 0; i < _values.Length; i++) ApplyGain(i, _values);
        }
        catch
        {
            Stop(); // the caller stops only what has started
            throw;
        }
    }

    public long Tune(double lo)
    {
        Check(SetFrequency((uint)lo), "tuning");
        // The block on its way and the one before it are old.
        return Ring.Written + 2 * _block + (long)(_settleTime * _rate);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnSamples(Transfer* t)
    {
        try
        {
            if (GCHandle.FromIntPtr(t->Context).Target is not AirspyBase radio) return -1;
            int n = 2 * t->Count;
            radio._block = t->Count;
            if (radio._floats.Length < n) radio._floats = new float[n];
            var from = new ReadOnlySpan<float>(t->Samples, n);
            var to = radio._floats.AsSpan(0, n);
            for (int i = 0; i < n; i++) to[i] = from[i] * radio._scale;
            radio.Ring.Write(to);
            return 0;
        }
        catch { return -1; } // nothing may go into native code
    }

    public void Stop()
    {
        if (!_streaming) return;
        StopStream();
        _streaming = false;
    }

    public void Dispose()
    {
        if (Handle == 0) return;
        Stop();
        CloseDevice();
        Handle = 0;
        _self.Free();
        GC.SuppressFinalize(this);
    }
}

/// <summary>Airspy R2 and Mini.</summary>
public sealed unsafe class AirspyRadio : AirspyBase
{
    private const int MaxGain = 21;

    // The library makes IQ of real samples, which halves a tone: 2 brings a full converter back to 0 dBFS.
    private AirspyRadio(nint device, uint[] rates) : base(device, rates,
    [
        new("Gain", 0, MaxGain, 1, 10, v => $"Step {v:0} of {MaxGain}"),
        new("Gain for", 0, 1, 1, 0, v => v > 0 ? "Weak signals" : "Strong signals"),
    ], 2, 0.003, 65536) { }

    public static AirspyRadio Open(ulong serial)
    {
        if (!AirspyApi.TryLoad()) throw new DeviceException("airspy.dll is missing.");
        nint device = 0;
        if (AirspyApi.OpenSerial(&device, serial) != 0 || device == 0)
            throw new DeviceException("The Airspy could not be opened. Close other programs that use it, and check its cable.");
        try
        {
            Check(AirspyApi.SetSampleType(device, AirspyApi.Float32Iq), "setting the sample type");
            return new(device, RatesOf(AirspyApi.GetSampleRates, device));
        }
        catch
        {
            AirspyApi.Close(device);
            throw;
        }
    }

    public override string Name => "Airspy";
    public override double MinHz => 24e6;
    public override double MaxHz => 1750e6;

    // Each step sets all three amplifiers, for little distortion or for little noise.
    private protected override void ApplyGain(int index, double[] values) =>
        Check((values[1] > 0 ? AirspyApi.SetSensitivityGain : AirspyApi.SetLinearityGain)(Handle, (byte)values[0]), "setting the gain");

    private protected override int SetRate(uint index) => AirspyApi.SetSampleRate(Handle, index);
    private protected override int SetFrequency(uint hz) => AirspyApi.SetFrequency(Handle, hz);
    private protected override int StartStream(delegate* unmanaged[Cdecl]<Transfer*, int> callback, nint context) => AirspyApi.Start(Handle, callback, context);
    private protected override void StopStream() => AirspyApi.Stop(Handle);
    private protected override void CloseDevice() => AirspyApi.Close(Handle);
}

/// <summary>Airspy HF+, Dual Port and Discovery.</summary>
public sealed unsafe class AirspyHfRadio : AirspyBase
{
    private AirspyHfRadio(nint device, uint[] rates) : base(device, rates,
    [
        new("HF attenuator", 0, 48, 6, 0),
        new("HF preamplifier", 0, 1, 1, 0, v => v > 0 ? "On" : "Off"),
        new("HF automatic gain", 0, 1, 1, 0, v => v > 0 ? "On, levels vary" : "Off"),
    ], 1, 0.01, 4992) { }

    public static AirspyHfRadio Open(ulong serial)
    {
        if (!AirspyHfApi.TryLoad()) throw new DeviceException("airspyhf.dll is missing.");
        nint device = 0;
        if (AirspyHfApi.OpenSerial(&device, serial) != 0 || device == 0)
            throw new DeviceException("The Airspy HF+ could not be opened. Close other programs that use it, and check its cable.");
        try { return new(device, RatesOf(AirspyHfApi.GetSampleRates, device)); }
        catch
        {
            AirspyHfApi.Close(device);
            throw;
        }
    }

    public override string Name => "Airspy HF+";
    public override double MinHz => 9e3;
    public override double MaxHz => 260e6;
    public override string? Notice => "The Airspy HF+ is made for 9 kHz to 31 MHz and 60 to 260 MHz. What it shows between 31 and 60 MHz is not reliable.";

    private protected override void ApplyGain(int index, double[] values)
    {
        byte value = (byte)values[index];
        Check(index switch
        {
            0 => AirspyHfApi.SetHfAttenuator(Handle, (byte)(value / 6)),
            1 => AirspyHfApi.SetHfLna(Handle, value),
            _ => AirspyHfApi.SetHfAgc(Handle, value),
        }, "setting the gain");
    }

    private protected override int SetRate(uint index) => AirspyHfApi.SetSampleRate(Handle, index);
    private protected override int SetFrequency(uint hz) => AirspyHfApi.SetFrequency(Handle, hz);
    private protected override int StartStream(delegate* unmanaged[Cdecl]<Transfer*, int> callback, nint context) => AirspyHfApi.Start(Handle, callback, context);
    private protected override void StopStream() => AirspyHfApi.Stop(Handle);
    private protected override void CloseDevice() => AirspyHfApi.Close(Handle);
}
