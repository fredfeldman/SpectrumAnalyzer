using System.Runtime.InteropServices;
using System.Text;
using SpectrumAnalyzer.Engine;
using static SpectrumAnalyzer.Native.BladeRfApi;

namespace SpectrumAnalyzer.Devices;

/// <summary>bladeRF 2.0 micro, x40 and x115. Receives only.</summary>
public sealed unsafe class BladeRfRadio : IIqRadio
{
    private const int BufferSamples = 8192;
    /// <summary>In seconds after a retune: the synthesizer, and buffers that were on their way.</summary>
    private const double SettleTime = 0.0015;

    private nint _device;
    private int _channel;
    private Thread? _reader;
    private volatile bool _run;
    private RateMode _mode;
    private double _lo, _gain;

    public BladeRfRadio(string? serial)
    {
        if (!TryLoad()) throw new DeviceException("bladeRF.dll is missing. Install the bladeRF software for Windows of nuand.com.");
        nint device;
        int result;
        fixed (byte* id = Encoding.ASCII.GetBytes($"*:serial={serial}\0")) result = Open(&device, serial is null ? null : id);
        if (result == ErrorNoDevice) throw new DeviceException("The bladeRF is not free. Close other programs that use it, and check its cable.");
        Check(result, "opening");
        _device = device;
        bool micro = Marshal.PtrToStringUTF8((nint)GetBoardName(device)) == "bladerf2";
        Name = micro ? "bladeRF 2.0 micro" : "bladeRF x40/x115";
        (MinHz, MaxHz) = RangeOf(GetFrequencyRange, device, 0, micro ? 47e6 : 237.5e6, micro ? 6e9 : 3.8e9);
        var (low, high) = RangeOf(GetGainRange, device, 0, 0, 60);
        _gain = Math.Clamp(20, low, high);
        Gains = [new("RX gain", low, high, 1, _gain)];
        Inputs = micro ? ["RX1", "RX2"] : [];
        bool usb3 = DeviceSpeed(device) == 2;
        if (!usb3) Notice = "The bladeRF is connected at USB 2 speed, which allows only 8 MS/s. In a USB 3 port, not behind a USB 2 hub, it sees more at once and sweeps faster.";
        double fastest = !usb3 ? 8e6 : micro ? 61.44e6 : 40e6;
        Rates = [.. new[] { 2e6, 4e6, 8e6, 16e6, 30.72e6, 40e6, 61.44e6 }.Where(r => r <= fastest).Select(r => new RateMode(r, r * 0.4))];
        SweepRate = Rates.Last(r => r.Rate <= 40e6);
        _mode = Rates[0];
        Check(SetGainMode(device, 0, GainManual), "setting the gain mode");
    }

    public string Name { get; }
    public double MinHz { get; }
    public double MaxHz { get; }
    public IReadOnlyList<RateMode> Rates { get; }
    public RateMode SweepRate { get; }
    public IReadOnlyList<GainControl> Gains { get; }
    public IReadOnlyList<string> Inputs { get; }
    public string? Notice { get; }
    public SampleRing Ring { get; } = new(1 << 22);

    public void SetGain(int index, double value)
    {
        _gain = value;
        Check(Native.BladeRfApi.SetGain(_device, _channel, (int)value), "setting the gain");
    }

    public void SetInput(int index)
    {
        int channel = index << 1;
        if (channel == _channel) return;
        bool running = _reader is not null;
        Stop();
        _channel = channel;
        Check(SetGainMode(_device, channel, GainManual), "setting the gain mode");
        if (running) Start(_mode, _lo);
    }

    private (double Rate, int Channel) _configured;

    public void Start(RateMode mode, double lo)
    {
        (_mode, _lo) = (mode, lo);
        if (_configured != (mode.Rate, _channel))
        {
            // The radio calibrates itself for this, which takes up to 2 s.
            _configured = default;
            uint actual;
            Check(SetSampleRate(_device, _channel, (uint)mode.Rate, &actual), "setting the sample rate");
            Check(SetBandwidth(_device, _channel, (uint)Math.Clamp(mode.Rate * 0.9, 1.5e6, 56e6), &actual), "setting the filter");
            _configured = (mode.Rate, _channel);
        }
        Check(SetFrequency(_device, _channel, (ulong)lo), "tuning");
        SetGain(0, _gain);
        Check(SyncConfig(_device, 0, FormatSc16Q11, 32, BufferSamples, 16, 3000), "preparing to receive");
        Check(EnableModule(_device, _channel, 1), "starting to receive");
        _run = true;
        _reader = new Thread(Receive) { IsBackground = true, Name = "bladeRF", Priority = ThreadPriority.Highest };
        _reader.Start();
    }

    private void Receive()
    {
        var raw = new short[2 * BufferSamples];
        var iq = new float[raw.Length];
        int failures = 0;
        while (_run)
        {
            int result;
            fixed (short* p = raw) result = SyncRx(_device, p, BufferSamples, null, 1000);
            if (result < 0)
            {
                // One timeout is no harm. Several mean that the board is gone.
                if (++failures < 3) continue;
                Ring.Fail($"The bladeRF stopped: {TextOf(result)}.");
                return;
            }
            failures = 0;
            for (int i = 0; i < raw.Length; i++) iq[i] = raw[i] * (1f / 2048);
            Ring.Write(iq);
        }
    }

    public long Tune(double lo)
    {
        if (lo == _lo) return Ring.Written;
        Check(SetFrequency(_device, _channel, (ulong)lo), "tuning");
        _lo = lo;
        return Ring.Written + BufferSamples + (long)(SettleTime * _mode.Rate);
    }

    public void Stop()
    {
        if (_reader is null) return;
        _run = false;
        _reader.Join();
        _reader = null;
        EnableModule(_device, _channel, 0);
    }

    public void Dispose()
    {
        if (_device == 0) return;
        Stop();
        Close(_device);
        _device = 0;
    }
}
