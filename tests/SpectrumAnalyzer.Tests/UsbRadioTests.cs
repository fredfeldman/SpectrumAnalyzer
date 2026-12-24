using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using SpectrumAnalyzer.Devices;
using SpectrumAnalyzer.Engine;
using SpectrumAnalyzer.Native;

namespace SpectrumAnalyzer.Tests;

/// <summary>
/// RTL-SDR and Airspy against stand-ins for their libraries, which give a tone at <see cref="ToneHz"/>.
/// One class, so that the tests run in turn: the stand-ins are static.
/// </summary>
public sealed unsafe class UsbRadioTests : IDisposable
{
    private const double ToneHz = 100.3e6;
    private static volatile uint _lo, _rate;
    private static volatile bool _run, _unplugged;
    private static volatile int _opened, _cancels, _agc, _gain, _gainKind, _sampleType, _attenuator, _refuseCancels;
    private static float _amplitude;
    private static Thread? _source;
    private static delegate* unmanaged[Cdecl]<AirspyCommon.Transfer*, int> _callback;
    private static nint _context;
    private static readonly uint[] AirspyRates = [10_000_000, 2_500_000], HfRates = [768_000, 192_000];

    public UsbRadioTests()
    {
        (_run, _unplugged) = (false, false);
        _opened = _cancels = _refuseCancels = 0;
        _agc = _gain = _gainKind = _sampleType = _attenuator = -1;
        _amplitude = 0.5f;

        RtlSdrApi.GetDeviceCount = &Three;
        RtlSdrApi.GetUsbStrings = &Strings;
        RtlSdrApi.Open = &OpenIndex;
        RtlSdrApi.Close = &Close;
        RtlSdrApi.SetCenterFreq = &SetLo;
        RtlSdrApi.SetSampleRate = &SetRateHz;
        RtlSdrApi.GetTunerType = &TunerType;
        RtlSdrApi.GetTunerGains = &TunerGains;
        RtlSdrApi.SetTunerGainMode = &SetAgc;
        RtlSdrApi.SetTunerGain = &SetTunerGain;
        RtlSdrApi.SetAgcMode = &SetAgc;
        RtlSdrApi.ResetBuffer = &Close0;
        RtlSdrApi.ReadAsync = &ReadAsync;
        RtlSdrApi.CancelAsync = &Cancel;

        AirspyApi.ListDevices = AirspyHfApi.ListDevices = &ListTwo;
        AirspyApi.OpenSerial = AirspyHfApi.OpenSerial = &OpenSerial;
        AirspyApi.Close = AirspyHfApi.Close = &Close;
        AirspyApi.GetSampleRates = &GetAirspyRates;
        AirspyHfApi.GetSampleRates = &GetHfRates;
        AirspyApi.SetSampleRate = &SetAirspyRate;
        AirspyHfApi.SetSampleRate = &SetHfRate;
        AirspyApi.SetSampleType = &SetSampleType;
        AirspyApi.SetFrequency = AirspyHfApi.SetFrequency = &SetLo;
        AirspyApi.SetLinearityGain = &SetLinearity;
        AirspyApi.SetSensitivityGain = &SetSensitivity;
        AirspyHfApi.SetHfAgc = &SetAgcByte;
        AirspyHfApi.SetHfAttenuator = &SetAttenuator;
        AirspyHfApi.SetHfLna = &SetAgcByte;
        AirspyApi.Start = AirspyHfApi.Start = &StartStream;
        AirspyApi.Stop = AirspyHfApi.Stop = &StopStream;
        RtlSdrApi.Loaded = AirspyApi.Loaded = AirspyHfApi.Loaded = true;
    }

    public void Dispose() => RtlSdrApi.Loaded = AirspyApi.Loaded = AirspyHfApi.Loaded = false;

    // ── Stand-ins ──

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static uint Three() => 3;

    /// <summary>Two with the same serial number, and one that is in use.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Strings(uint index, byte* maker, byte* product, byte* serial)
    {
        if (index == 1) return -1;
        Put(maker, "RTLSDRBlog"); Put(product, index == 0 ? "RTL2838UHIDIR" : "Blog V4"); Put(serial, "00000001");
        return 0;
        static void Put(byte* to, string text) => Encoding.ASCII.GetBytes(text + "\0").CopyTo(new Span<byte>(to, 256));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int OpenIndex(nint* device, uint index) { *device = 100 + (nint)index; _opened++; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int OpenSerial(nint* device, ulong serial) { *device = (nint)serial; _opened++; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int Close(nint device) { Assert.False(_run); _opened--; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int Close0(nint device) => 0;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int SetLo(nint device, uint hz) { _lo = hz; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int SetRateHz(nint device, uint hz) { _rate = hz; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static RtlSdrApi.Tuner TunerType(nint device) => device == 102 ? RtlSdrApi.Tuner.R828D : RtlSdrApi.Tuner.R820T;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int SetAgc(nint device, int on) { _agc = on; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int SetAgcByte(nint device, byte on) { _agc = on; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int SetTunerGain(nint device, int gain) { _gain = gain; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int SetLinearity(nint device, byte gain) { (_gainKind, _gain) = (0, gain); return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int SetSensitivity(nint device, byte gain) { (_gainKind, _gain) = (1, gain); return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int SetAttenuator(nint device, byte step) { _attenuator = step; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int SetSampleType(nint device, int type) { _sampleType = type; return 0; }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int TunerGains(nint device, int* gains)
    {
        int[] all = [0, 90, 270, 300, 496];
        if (gains != null) all.CopyTo(new Span<int>(gains, all.Length));
        return all.Length;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int GetAirspyRates(nint device, uint* to, uint count) => Rates(AirspyRates, to, count);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int GetHfRates(nint device, uint* to, uint count) => Rates(HfRates, to, count);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int SetAirspyRate(nint device, uint index) { _rate = AirspyRates[index]; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] private static int SetHfRate(nint device, uint index) { _rate = HfRates[index]; return 0; }

    private static int Rates(uint[] rates, uint* to, uint count)
    {
        if (count == 0) *to = (uint)rates.Length; else rates.CopyTo(new Span<uint>(to, (int)count));
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ListTwo(ulong* serials, int count)
    {
        (serials[0], serials[1]) = (0x35AC63DC2D8C7A4F, 0x42);
        return 2;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ReadAsync(nint device, delegate* unmanaged[Cdecl]<byte*, uint, nint, void> callback, nint context, uint buffers, uint length)
    {
        _run = true;
        var iq = new float[length];
        var data = new byte[length];
        double phase = 0;
        while (_run && !_unplugged)
        {
            Tone(iq, ref phase);
            for (int i = 0; i < data.Length; i++) data[i] = (byte)Math.Round(127.5 + 127.5 * iq[i]);
            fixed (byte* p = data) callback(p, length, context);
        }
        _run = false;
        return _unplugged ? -1 : 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Cancel(nint device)
    {
        if (_cancels++ < _refuseCancels) return -2;
        _run = false;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StartStream(nint device, delegate* unmanaged[Cdecl]<AirspyCommon.Transfer*, int> callback, nint context)
    {
        _callback = callback;
        (_context, _run) = (context, true);
        _source = new Thread(() =>
        {
            var iq = new float[2 * 4096];
            double phase = 0;
            while (_run)
            {
                Tone(iq, ref phase);
                fixed (float* p = iq)
                {
                    var t = new AirspyCommon.Transfer { Context = _context, Samples = p, Count = 4096 };
                    Assert.Equal(0, _callback(&t));
                }
            }
        });
        _source.Start();
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StopStream(nint device)
    {
        _run = false;
        _source!.Join();
        return 0;
    }

    /// <summary>Slower than a true radio would be never matters: positions count samples, not time.</summary>
    private static void Tone(float[] iq, ref double phase)
    {
        double offset = ToneHz - _lo, step = Math.Abs(offset) < _rate / 2.0 ? 2 * Math.PI * offset / _rate : 0;
        for (int i = 0; i < iq.Length; i += 2)
        {
            (iq[i], iq[i + 1]) = step == 0 ? (0, 0) : (_amplitude * (float)Math.Cos(phase), _amplitude * (float)Math.Sin(phase));
            phase += step;
        }
        phase %= 2 * Math.PI;
        Thread.Sleep(1);
    }

    // ── Tests ──

    private static SweepFrame Measure(IIqRadio radio, double start, double stop)
    {
        using var analyzer = new IqAnalyzer(radio);
        SweepFrame? last = null;
        int complete = 0;
        using var cancel = new CancellationTokenSource(20000);
        analyzer.Run(new(start, stop), f =>
        {
            if (!f.Complete) return;
            last = f;
            if (++complete == 2) cancel.Cancel();
        }, cancel.Token);
        return last!;
    }

    private static void HasTone(SweepFrame frame, double level)
    {
        int top = Array.IndexOf(frame.Levels, frame.Levels.Max());
        Assert.Equal(ToneHz, frame.FrequencyAt(top), 2 * Math.Max(frame.StepHz, frame.Rbw));
        Assert.Equal(level, frame.Levels[top], 1.0);
        // Old samples after a retune would show the tone again elsewhere.
        double near = 8 * Math.Max(frame.StepHz, frame.Rbw);
        Assert.All(Enumerable.Range(0, frame.Levels.Length).Where(i => Math.Abs(frame.FrequencyAt(i) - ToneHz) > near), i => Assert.True(frame.Levels[i] < level - 35, $"{frame.FrequencyAt(i)}: {frame.Levels[i]}"));
    }

    [Theory]
    [InlineData(100e6, 100.5e6)]
    [InlineData(96e6, 106e6)]
    public void RtlSdr_shows_a_tone_where_it_is(double start, double stop)
    {
        HasTone(Measure(new RtlSdrRadio("00000001"), start, stop), -6);
        Assert.Equal(0, _opened);
    }

    [Theory]
    [InlineData(100e6, 100.5e6)]
    [InlineData(80e6, 120e6)]
    public void Airspy_shows_a_tone_where_it_is(double start, double stop)
    {
        _amplitude = 0.25f; // the library gives half of what the converter saw
        HasTone(Measure(AirspyRadio.Open(0x42), start, stop), -6);
        Assert.Equal(AirspyApi.Float32Iq, _sampleType);
        Assert.Equal(0, _opened);
    }

    [Theory]
    [InlineData(100.25e6, 100.29e6 + 0.02e6)]
    [InlineData(99e6, 102e6)]
    public void Airspy_HF_shows_a_tone_where_it_is(double start, double stop)
    {
        HasTone(Measure(AirspyHfRadio.Open(0x42), start, stop), -6);
        Assert.Equal(0, _opened);
    }

    [Fact]
    public void RtlSdr_dongles_with_the_same_serial_number_stay_apart()
    {
        var dongles = RtlSdrApi.List();
        Assert.Equal([("00000001", 0), (null, 0), ("00000001", 1)], dongles.Select(d => (d.Serial, d.Copy)));
        using var plain = new RtlSdrRadio("00000001");
        using var v4 = new RtlSdrRadio("00000001", 1);
        Assert.Equal(24e6, plain.MinHz);
        Assert.Equal(500e3, v4.MinHz);
        Assert.Contains("V4", v4.Name);
        Assert.Throws<DeviceException>(() => new RtlSdrRadio("00000001", 2));
    }

    [Fact]
    public void RtlSdr_gain_takes_only_the_steps_of_the_tuner()
    {
        using var radio = new RtlSdrRadio("00000001");
        var gain = Assert.Single(radio.Gains);
        Assert.Equal(270, _gain);
        Assert.Equal("27.0 dB", gain.TextOf(gain.Default));
        radio.SetGain(0, gain.Maximum);
        Assert.Equal(496, _gain);
    }

    [Fact]
    public void RtlSdr_stops_also_when_the_library_misses_the_first_requests()
    {
        _refuseCancels = 3;
        using var radio = new RtlSdrRadio("00000001");
        radio.Start(radio.Rates[0], 100e6);
        radio.Stop();
        Assert.True(_cancels >= 4);
        Assert.False(_run);
    }

    [Fact]
    public void An_RtlSdr_that_is_unplugged_gives_an_error()
    {
        using var radio = new RtlSdrRadio("00000001");
        radio.Start(radio.Rates[0], 100e6);
        _unplugged = true;
        Assert.Contains("RTL-SDR", Assert.Throws<DeviceException>(ReadOn).Message);

        void ReadOn()
        {
            while (true) radio.Ring.Read(new float[1024], radio.Ring.Written, default);
        }
    }

    [Fact]
    public void Airspy_gain_is_for_strong_or_for_weak_signals()
    {
        using var radio = AirspyRadio.Open(0x42);
        Assert.Equal([2.5e6, 10e6], radio.Rates.Select(r => r.Rate));
        radio.SetGain(0, 15);
        Assert.Equal((0, 15), (_gainKind, _gain));
        radio.SetGain(1, 1);
        Assert.Equal((1, 15), (_gainKind, _gain));
    }

    [Fact]
    public void Airspy_HF_attenuator_counts_in_steps_of_6_dB()
    {
        using var radio = AirspyHfRadio.Open(0x42);
        radio.SetGain(0, 48);
        Assert.Equal(8, _attenuator);
    }

    [Fact]
    public void Airspy_radios_are_found_by_serial_number() =>
        Assert.Equal([0x35AC63DC2D8C7A4Ful, 0x42ul], AirspyCommon.List(AirspyApi.ListDevices));

    /// <summary>With the true libraries, when they are on this computer. No radio is needed.</summary>
    [Fact]
    public void The_true_libraries_have_all_that_is_called()
    {
        Dispose();
        if (RtlSdrApi.TryLoad()) RtlSdrApi.List();
        if (AirspyApi.TryLoad()) AirspyCommon.List(AirspyApi.ListDevices);
        if (AirspyHfApi.TryLoad()) AirspyCommon.List(AirspyHfApi.ListDevices);
    }
}
