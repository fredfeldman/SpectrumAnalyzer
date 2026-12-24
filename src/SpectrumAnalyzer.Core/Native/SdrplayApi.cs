using System.Runtime.InteropServices;

namespace SpectrumAnalyzer.Native;

/// <summary>
/// What the analyzer needs of the SDRplay API 3, which comes with SDRplay's installer. The structs are those of
/// sdrplay_api*.h 3.15, in full, because their size matters. From HackRFTuner.
/// </summary>
internal static unsafe class SdrplayApi
{
    [StructLayout(LayoutKind.Sequential)]
    public struct DeviceT
    {
        public fixed byte SerNo[64];
        public byte HwVer;
        public int Tuner;              // sdrplay_api_TunerSelectT
        public int RspDuoMode;         // sdrplay_api_RspDuoModeT
        public byte Valid;
        public double RspDuoSampleFreq;
        public nint Dev;
    }

    [StructLayout(LayoutKind.Sequential)] public struct FsFreqT { public double FsHz; public byte SyncUpdate, ReCal; }
    [StructLayout(LayoutKind.Sequential)] public struct SyncUpdateT { public uint SampleNum, Period; }
    [StructLayout(LayoutKind.Sequential)] public struct ResetFlagsT { public byte Gain, Rf, Fs; }
    [StructLayout(LayoutKind.Sequential)] public struct Rsp1aParamsT { public byte RfNotch, RfDabNotch; }
    [StructLayout(LayoutKind.Sequential)] public struct Rsp2ParamsT { public byte ExtRefOutputEn; }
    [StructLayout(LayoutKind.Sequential)] public struct RspDuoParamsT { public int ExtRefOutputEn; }
    [StructLayout(LayoutKind.Sequential)]
    public struct RspDxParamsT { public byte HdrEnable, BiasTEnable; public int AntennaSel; public byte RfNotch, RfDabNotch; }

    [StructLayout(LayoutKind.Sequential)]
    public struct DevParamsT
    {
        public double Ppm;
        public FsFreqT FsFreq;
        public SyncUpdateT SyncUpdate;
        public ResetFlagsT ResetFlags;
        public int Mode;               // ISOCH / BULK
        public uint SamplesPerPkt;
        public Rsp1aParamsT Rsp1a;
        public Rsp2ParamsT Rsp2;
        public RspDuoParamsT RspDuo;
        public RspDxParamsT RspDx;
    }

    [StructLayout(LayoutKind.Sequential)] public struct GainValuesT { public float Curr, Max, Min; }
    [StructLayout(LayoutKind.Sequential)]
    public struct GainT { public int GRdB; public byte LnaState, SyncUpdate; public int MinGr; public GainValuesT GainVals; }
    [StructLayout(LayoutKind.Sequential)] public struct RfFreqT { public double RfHz; public byte SyncUpdate; }
    [StructLayout(LayoutKind.Sequential)]
    public struct DcOffsetTunerT { public byte DcCal, SpeedUp; public int TrackTime, RefreshRateTime; }

    [StructLayout(LayoutKind.Sequential)]
    public struct TunerParamsT
    {
        public int BwType;             // kHz: 200, 300, 600, 1536, 5000, 6000, 7000, 8000
        public int IfType;             // kHz: 0 = zero IF
        public int LoMode;
        public GainT Gain;
        public RfFreqT RfFreq;
        public DcOffsetTunerT DcOffsetTuner;
    }

    [StructLayout(LayoutKind.Sequential)] public struct DcOffsetT { public byte DcEnable, IqEnable; }
    [StructLayout(LayoutKind.Sequential)] public struct DecimationT { public byte Enable, Factor, WideBandSignal; }
    [StructLayout(LayoutKind.Sequential)]
    public struct AgcT
    {
        public int Enable;             // 0 off, 1 100 Hz, 2 50 Hz, 3 5 Hz, 4 ctrl
        public int SetPointDbfs;
        public ushort AttackMs, DecayMs, DecayDelayMs, DecayThresholdDb;
        public int SyncUpdate;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct ControlParamsT { public DcOffsetT DcOffset; public DecimationT Decimation; public AgcT Agc; public int AdsbMode; }

    [StructLayout(LayoutKind.Sequential)] public struct Rsp1aTunerParamsT { public byte BiasTEnable; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Rsp2TunerParamsT { public byte BiasTEnable; public int AmPortSel; public int AntennaSel; public byte RfNotch; }
    [StructLayout(LayoutKind.Sequential)]
    public struct RspDuoTunerParamsT
    {
        public byte BiasTEnable; public int Tuner1AmPortSel; public byte Tuner1AmNotch, RfNotch, RfDabNotch;
        public byte ResetSlaveGain, ResetSlaveRf;
    }
    [StructLayout(LayoutKind.Sequential)] public struct RspDxTunerParamsT { public int HdrBw; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RxChannelParamsT
    {
        public TunerParamsT Tuner;
        public ControlParamsT Ctrl;
        public Rsp1aTunerParamsT Rsp1a;
        public Rsp2TunerParamsT Rsp2;
        public RspDuoTunerParamsT RspDuo;
        public RspDxTunerParamsT RspDx;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DeviceParamsT { public DevParamsT* DevParams; public RxChannelParamsT* RxA; public RxChannelParamsT* RxB; }

    [StructLayout(LayoutKind.Sequential)]
    public struct StreamCbParamsT { public uint FirstSampleNum; public int GrChanged, RfChanged, FsChanged; public uint NumSamples; }

    [StructLayout(LayoutKind.Sequential)]
    public struct CallbackFnsT
    {
        public delegate* unmanaged[Cdecl]<short*, short*, void*, uint, uint, void*, void> StreamA;
        public delegate* unmanaged[Cdecl]<short*, short*, void*, uint, uint, void*, void> StreamB;
        public delegate* unmanaged[Cdecl]<int, int, void*, void*, void> Event;
    }

    public const int Success = 0, Fail = 1, OutOfRange = 3, ServiceNotResponding = 14;
    public const int UpdateGain = 0x8000, UpdateFrequency = 0x20000, UpdateOverloadAck = 0x04000000;
    public const int UpdateRsp2AmPort = 0x100, UpdateRsp2Antenna = 0x200, UpdateDxAntenna = 0x4;
    public const byte Rsp1 = 1, Rsp1A = 255, Rsp2 = 2, RspDuo = 3, RspDx = 4, Rsp1B = 6, RspDxR2 = 7;

    public static delegate* unmanaged[Cdecl]<int> Open;
    public static delegate* unmanaged[Cdecl]<int> Close;
    private static delegate* unmanaged[Cdecl]<float*, int> _apiVersion;
    public static delegate* unmanaged[Cdecl]<int> LockApi;
    public static delegate* unmanaged[Cdecl]<int> UnlockApi;
    public static delegate* unmanaged[Cdecl]<DeviceT*, uint*, uint, int> GetDevices;
    public static delegate* unmanaged[Cdecl]<DeviceT*, int> SelectDevice;
    public static delegate* unmanaged[Cdecl]<DeviceT*, int> ReleaseDevice;
    private static delegate* unmanaged[Cdecl]<int, byte*> _errorString;
    public static delegate* unmanaged[Cdecl]<nint, DeviceParamsT**, int> GetDeviceParams;
    public static delegate* unmanaged[Cdecl]<nint, CallbackFnsT*, void*, int> Init;
    public static delegate* unmanaged[Cdecl]<nint, int> Uninit;
    public static delegate* unmanaged[Cdecl]<nint, int, int, int, int> Update;

    private static readonly object Loading = new();
    private static bool _loaded;

    /// <returns>False when SDRplay's API is not installed.</returns>
    public static bool TryLoad()
    {
        lock (Loading)
        {
            if (_loaded) return true;
            string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SDRplay", "API", "x64", "sdrplay_api.dll");
            if (!NativeLibrary.TryLoad("sdrplay_api.dll", out nint lib) && !NativeLibrary.TryLoad(installed, out lib)) return false;
            nint F(string name) => NativeLibrary.GetExport(lib, "sdrplay_api_" + name);
            Open = (delegate* unmanaged[Cdecl]<int>)F("Open");
            Close = (delegate* unmanaged[Cdecl]<int>)F("Close");
            _apiVersion = (delegate* unmanaged[Cdecl]<float*, int>)F("ApiVersion");
            LockApi = (delegate* unmanaged[Cdecl]<int>)F("LockDeviceApi");
            UnlockApi = (delegate* unmanaged[Cdecl]<int>)F("UnlockDeviceApi");
            GetDevices = (delegate* unmanaged[Cdecl]<DeviceT*, uint*, uint, int>)F("GetDevices");
            SelectDevice = (delegate* unmanaged[Cdecl]<DeviceT*, int>)F("SelectDevice");
            ReleaseDevice = (delegate* unmanaged[Cdecl]<DeviceT*, int>)F("ReleaseDevice");
            _errorString = (delegate* unmanaged[Cdecl]<int, byte*>)F("GetErrorString");
            GetDeviceParams = (delegate* unmanaged[Cdecl]<nint, DeviceParamsT**, int>)F("GetDeviceParams");
            Init = (delegate* unmanaged[Cdecl]<nint, CallbackFnsT*, void*, int>)F("Init");
            Uninit = (delegate* unmanaged[Cdecl]<nint, int>)F("Uninit");
            Update = (delegate* unmanaged[Cdecl]<nint, int, int, int, int>)F("Update");
            return _loaded = true;
        }
    }

    public static void Check(int result, string action)
    {
        if (result == Success) return;
        throw new DeviceException(result == ServiceNotResponding
            ? "The SDRplay service does not answer. Start \"SDRplayAPIService\" in Windows Services."
            : $"SDRplay: {action} failed: {Marshal.PtrToStringUTF8((nint)_errorString(result))} ({result}).");
    }

    public static void OpenApi()
    {
        Check(Open(), "opening the API");
        float version;
        if (_apiVersion(&version) == Success && version is >= 3.07f and < 4) return;
        Close();
        throw new DeviceException($"The SDRplay API {version:0.00} does not fit this program. Install version 3.15.");
    }

    public static string SerialOf(DeviceT* d) => Marshal.PtrToStringUTF8((nint)d->SerNo) ?? "";

    /// <summary>The receivers that no other program uses.</summary>
    public static List<(string Serial, string Model)> List()
    {
        OpenApi();
        try
        {
            var devices = stackalloc DeviceT[16];
            uint count = 0;
            LockApi();
            int result = GetDevices(devices, &count, 16);
            UnlockApi();
            Check(result, "listing the receivers");
            var found = new List<(string, string)>();
            for (int i = 0; i < count; i++) found.Add((SerialOf(&devices[i]), ModelOf(devices[i].HwVer)));
            return found;
        }
        finally { Close(); }
    }

    public static string ModelOf(byte hardware) => hardware switch
    {
        Rsp1 => "RSP1", Rsp1A => "RSP1A", Rsp1B => "RSP1B", Rsp2 => "RSP2", RspDuo => "RSPduo", RspDx => "RSPdx", RspDxR2 => "RSPdx-R2", _ => "RSP",
    };

    /// <summary>The highest LNA state, with the least gain, from the tables of the API specification.</summary>
    public static int MaxLnaState(byte hardware, double hz)
    {
        double m = hz / 1e6;
        return hardware switch
        {
            Rsp1 => 3,
            Rsp1A or Rsp1B or RspDuo => m < 60 ? 6 : m < 1000 ? 9 : 8,
            Rsp2 => m < 420 ? 8 : 5,
            RspDx or RspDxR2 => m < 12 ? 18 : m < 50 ? 19 : m < 60 ? 24 : m < 250 ? 26 : m < 420 ? 27 : m < 1000 ? 20 : 18,
            _ => 9,
        };
    }
}
