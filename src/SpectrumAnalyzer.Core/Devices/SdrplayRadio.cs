using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SpectrumAnalyzer.Engine;
using SpectrumAnalyzer.Native;
using static SpectrumAnalyzer.Native.SdrplayApi;

namespace SpectrumAnalyzer.Devices;

/// <summary>SDRplay RSP receivers. An RSPduo works with its first tuner.</summary>
public sealed unsafe class SdrplayRadio : IIqRadio
{
    private const int TunerA = 1;
    /// <summary>In seconds after the API says that it has retuned.</summary>
    private const double SettleTime = 0.001;

    private readonly DeviceT* _device;
    private readonly CallbackFnsT* _callbacks;
    private readonly DeviceParamsT* _params;
    private readonly byte _hardware;
    private readonly AutoResetEvent _retuned = new(false);
    private GCHandle _self;
    private bool _streaming, _disposed;
    private int _lnaWanted;
    private long _from;
    private double _rate;
    private float[] _floats = [];

    public SdrplayRadio(string? serial)
    {
        if (!TryLoad()) throw new DeviceException("The SDRplay API is missing. Install it from sdrplay.com.");
        OpenApi();
        _device = (DeviceT*)NativeMemory.AllocZeroed((nuint)sizeof(DeviceT));
        _callbacks = (CallbackFnsT*)NativeMemory.AllocZeroed((nuint)sizeof(CallbackFnsT));
        bool selected = false;
        try
        {
            LockApi();
            try
            {
                var devices = stackalloc DeviceT[16];
                uint count = 0;
                Check(GetDevices(devices, &count, 16), "listing the receivers");
                int pick = -1;
                for (int i = 0; i < count && pick < 0; i++) if (serial is null || SerialOf(&devices[i]) == serial) pick = i;
                if (pick < 0) throw new DeviceException("The SDRplay is not free. Close other programs that use it, such as SDRconnect or SDRuno, and check its cable.");
                *_device = devices[pick];
                if (_device->HwVer == RspDuo) (_device->Tuner, _device->RspDuoMode) = (TunerA, 1);
                Check(SelectDevice(_device), "opening");
                selected = true;
            }
            finally { UnlockApi(); }
            DeviceParamsT* p;
            Check(GetDeviceParams(_device->Dev, &p), "reading the parameters");
            _params = p;
        }
        catch
        {
            if (selected) ReleaseDevice(_device);
            NativeMemory.Free(_device);
            NativeMemory.Free(_callbacks);
            SdrplayApi.Close();
            throw;
        }

        _hardware = _device->HwVer;
        Name = "SDRplay " + ModelOf(_hardware);
        int maxLna = new[] { 1e6, 30e6, 55e6, 100e6, 300e6, 500e6, 1.5e9 }.Max(f => MaxLnaState(_hardware, f));
        _lnaWanted = Math.Min(4, maxLna);
        Gains =
        [
            new("RF attenuation step", 0, maxLna, 1, _lnaWanted, v => v == 0 ? "0, most gain" : $"{v:0}"),
            new("IF gain", 0, 39, 1, 20),
        ];
        Inputs = _hardware switch
        {
            RspDx or RspDxR2 => ["Antenna A", "Antenna B", "Antenna C"],
            Rsp2 => ["Antenna A", "Antenna B", "Hi-Z"],
            _ => [],
        };

        var rx = _params->RxA;
        (rx->Tuner.IfType, rx->Tuner.LoMode) = (0, 1);
        (rx->Tuner.Gain.MinGr, rx->Tuner.Gain.GRdB) = (20, 59 - 20);
        rx->Ctrl.Decimation.Enable = 0;
        (rx->Ctrl.DcOffset.DcEnable, rx->Ctrl.DcOffset.IqEnable) = (1, 1);
        rx->Ctrl.Agc.Enable = 0;
        rx->Ctrl.Agc.SetPointDbfs = -30;
        _callbacks->StreamA = &OnSamples;
        _callbacks->StreamB = &OnSamples;
        _callbacks->Event = &OnEvent;
        _self = GCHandle.Alloc(this);
    }

    public string Name { get; }
    public double MinHz => 1e3;
    public double MaxHz => 2e9;
    public IReadOnlyList<RateMode> Rates { get; } = [new(2e6, 0.7e6), new(6e6, 2.4e6), new(8e6, 3.35e6)];
    public RateMode SweepRate => Rates[^1];
    public IReadOnlyList<GainControl> Gains { get; }
    public IReadOnlyList<string> Inputs { get; }
    public SampleRing Ring { get; } = new();

    public void Start(RateMode mode, double lo)
    {
        _rate = mode.Rate;
        _params->DevParams->FsFreq.FsHz = mode.Rate;
        _params->RxA->Tuner.BwType = mode.Rate >= 8e6 ? 8000 : mode.Rate >= 6e6 ? 6000 : 1536;
        _params->RxA->Tuner.RfFreq.RfHz = lo;
        _params->RxA->Tuner.Gain.LnaState = LnaAt(lo);

        // Soon after another stream, the service often answers with a bare failure. It passes.
        int result = Fail;
        foreach (int wait in (int[])[0, 300, 700, 1500])
        {
            if (wait > 0) { Uninit(_device->Dev); Thread.Sleep(wait); }
            result = Init(_device->Dev, _callbacks, (void*)GCHandle.ToIntPtr(_self));
            if (result != Fail) break;
        }
        Check(result, "starting to receive");
        _streaming = true;
    }

    /// <summary>How many steps there are depends on the band.</summary>
    private byte LnaAt(double hz) => (byte)Math.Min(_lnaWanted, MaxLnaState(_hardware, hz));

    private void Apply(int reason, int extended, string action)
    {
        if (_streaming) Check(Update(_device->Dev, TunerA, reason, extended), action);
    }

    public long Tune(double lo)
    {
        var tuner = &_params->RxA->Tuner;
        if (tuner->RfFreq.RfHz == lo) return Ring.Written;
        byte lna = LnaAt(lo);
        int reason = UpdateFrequency;
        if (lna != tuner->Gain.LnaState) reason |= UpdateGain;
        (tuner->RfFreq.RfHz, tuner->Gain.LnaState) = (lo, lna);
        _retuned.Reset();
        Apply(reason, 0, "tuning");
        // The stream marks the first samples of the new frequency.
        if (!_retuned.WaitOne(500)) return Ring.Written + (long)(0.02 * _rate);
        return Interlocked.Read(ref _from) + (long)(SettleTime * _rate);
    }

    public void SetGain(int index, double value)
    {
        var gain = &_params->RxA->Tuner.Gain;
        if (index == 0)
        {
            _lnaWanted = (int)value;
            gain->LnaState = LnaAt(_params->RxA->Tuner.RfFreq.RfHz);
        }
        else gain->GRdB = 59 - (int)value;
        Apply(UpdateGain, 0, "setting the gain");
    }

    public void SetInput(int index)
    {
        if (_hardware == Rsp2)
        {
            _params->RxA->Rsp2.AntennaSel = index == 1 ? 6 : 5;
            _params->RxA->Rsp2.AmPortSel = index == 2 ? 1 : 0;
            Apply(UpdateRsp2Antenna | UpdateRsp2AmPort, 0, "choosing the antenna");
        }
        else if (Inputs.Count > 0)
        {
            _params->DevParams->RspDx.AntennaSel = index;
            Apply(0, UpdateDxAntenna, "choosing the antenna");
        }
    }

    public void Stop()
    {
        if (!_streaming) return;
        _streaming = false;
        Uninit(_device->Dev);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSamples(short* i, short* q, void* parameters, uint count, uint reset, void* context)
    {
        try
        {
            if (GCHandle.FromIntPtr((nint)context).Target is not SdrplayRadio radio) return;
            if (parameters != null && ((StreamCbParamsT*)parameters)->RfChanged != 0)
            {
                Interlocked.Exchange(ref radio._from, radio.Ring.Written);
                radio._retuned.Set();
            }
            if (radio._floats.Length < 2 * count) radio._floats = new float[2 * count];
            var iq = radio._floats;
            for (int k = 0; k < count; k++) (iq[2 * k], iq[2 * k + 1]) = (i[k] * (1f / 32768), q[k] * (1f / 32768));
            radio.Ring.Write(iq.AsSpan(0, (int)(2 * count)));
        }
        catch { } // nothing may go into native code
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnEvent(int id, int tuner, void* parameters, void* context)
    {
        try
        {
            if (GCHandle.FromIntPtr((nint)context).Target is not SdrplayRadio radio) return;
            // An overload must be acknowledged, or the API tells of no other.
            if (id == 1) Update(radio._device->Dev, tuner, UpdateOverloadAck, 0);
            if (id is 2 or 4) radio.Ring.Fail("The SDRplay is gone. Check its cable.");
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        ReleaseDevice(_device);
        SdrplayApi.Close();
        _self.Free();
        NativeMemory.Free(_callbacks);
        NativeMemory.Free(_device);
    }
}
