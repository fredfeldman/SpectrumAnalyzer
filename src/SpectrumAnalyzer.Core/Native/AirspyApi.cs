using System.Runtime.InteropServices;

namespace SpectrumAnalyzer.Native;

/// <summary>What libairspy and libairspyhf have in common.</summary>
internal static unsafe class AirspyCommon
{
    /// <summary>The start of the transfer of both libraries. That of libairspy has the sample type after it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Transfer
    {
        public nint Device, Context;
        /// <summary>I and Q in turn.</summary>
        public float* Samples;
        /// <summary>Pairs of I and Q.</summary>
        public int Count;
        public ulong Dropped;
    }

    public static List<ulong> List(delegate* unmanaged[Cdecl]<ulong*, int, int> list)
    {
        const int Room = 32;
        ulong* serials = stackalloc ulong[Room];
        int count = Math.Min(list(serials, Room), Room);
        var found = new List<ulong>();
        for (int i = 0; i < count; i++) found.Add(serials[i]);
        return found;
    }

    /// <summary>In the order of the library, which counts them from 0.</summary>
    public static uint[] RatesOf(delegate* unmanaged[Cdecl]<nint, uint*, uint, int> get, nint device)
    {
        uint count = 0;
        if (get(device, &count, 0) != 0 || count is 0 or > 100) throw new DeviceException("The Airspy does not tell its sample rates. Unplug it and plug it in again.");
        var rates = new uint[count];
        fixed (uint* p = rates)
            if (get(device, p, count) != 0) throw new DeviceException("The Airspy does not tell its sample rates. Unplug it and plug it in again.");
        return rates;
    }

    public static void Check(int result, string action)
    {
        if (result < 0) throw new DeviceException($"Airspy: {action} failed ({result}).");
    }
}

/// <summary>What the analyzer needs of libairspy, for Airspy R2 and Mini.</summary>
internal static unsafe class AirspyApi
{
    public const int Float32Iq = 0;

    public static delegate* unmanaged[Cdecl]<ulong*, int, int> ListDevices;
    public static delegate* unmanaged[Cdecl]<nint*, ulong, int> OpenSerial;
    public static delegate* unmanaged[Cdecl]<nint, int> Close;
    public static delegate* unmanaged[Cdecl]<nint, uint*, uint, int> GetSampleRates;
    public static delegate* unmanaged[Cdecl]<nint, uint, int> SetSampleRate;
    public static delegate* unmanaged[Cdecl]<nint, int, int> SetSampleType;
    public static delegate* unmanaged[Cdecl]<nint, uint, int> SetFrequency;
    public static delegate* unmanaged[Cdecl]<nint, byte, int> SetLinearityGain;
    public static delegate* unmanaged[Cdecl]<nint, byte, int> SetSensitivityGain;
    public static delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<AirspyCommon.Transfer*, int>, nint, int> Start;
    public static delegate* unmanaged[Cdecl]<nint, int> Stop;

    private static readonly object Loading = new();
    internal static bool Loaded;

    /// <returns>False when the library is not on this computer.</returns>
    public static bool TryLoad()
    {
        lock (Loading)
        {
            if (Loaded) return true;
            if (!LibraryFiles.TryLoad("airspy", ["airspy.dll", "libairspy.dll"], out nint lib)) return false;
            nint F(string name) => NativeLibrary.GetExport(lib, "airspy_" + name);
            ListDevices = (delegate* unmanaged[Cdecl]<ulong*, int, int>)F("list_devices");
            OpenSerial = (delegate* unmanaged[Cdecl]<nint*, ulong, int>)F("open_sn");
            Close = (delegate* unmanaged[Cdecl]<nint, int>)F("close");
            GetSampleRates = (delegate* unmanaged[Cdecl]<nint, uint*, uint, int>)F("get_samplerates");
            SetSampleRate = (delegate* unmanaged[Cdecl]<nint, uint, int>)F("set_samplerate");
            SetSampleType = (delegate* unmanaged[Cdecl]<nint, int, int>)F("set_sample_type");
            SetFrequency = (delegate* unmanaged[Cdecl]<nint, uint, int>)F("set_freq");
            SetLinearityGain = (delegate* unmanaged[Cdecl]<nint, byte, int>)F("set_linearity_gain");
            SetSensitivityGain = (delegate* unmanaged[Cdecl]<nint, byte, int>)F("set_sensitivity_gain");
            Start = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<AirspyCommon.Transfer*, int>, nint, int>)F("start_rx");
            Stop = (delegate* unmanaged[Cdecl]<nint, int>)F("stop_rx");
            return Loaded = true;
        }
    }
}

/// <summary>What the analyzer needs of libairspyhf, for Airspy HF+.</summary>
internal static unsafe class AirspyHfApi
{
    public static delegate* unmanaged[Cdecl]<ulong*, int, int> ListDevices;
    public static delegate* unmanaged[Cdecl]<nint*, ulong, int> OpenSerial;
    public static delegate* unmanaged[Cdecl]<nint, int> Close;
    public static delegate* unmanaged[Cdecl]<nint, uint*, uint, int> GetSampleRates;
    public static delegate* unmanaged[Cdecl]<nint, uint, int> SetSampleRate;
    public static delegate* unmanaged[Cdecl]<nint, uint, int> SetFrequency;
    public static delegate* unmanaged[Cdecl]<nint, byte, int> SetHfAgc;
    /// <summary>0 to 8, in steps of 6 dB.</summary>
    public static delegate* unmanaged[Cdecl]<nint, byte, int> SetHfAttenuator;
    public static delegate* unmanaged[Cdecl]<nint, byte, int> SetHfLna;
    public static delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<AirspyCommon.Transfer*, int>, nint, int> Start;
    public static delegate* unmanaged[Cdecl]<nint, int> Stop;

    private static readonly object Loading = new();
    internal static bool Loaded;

    /// <returns>False when the library is not on this computer.</returns>
    public static bool TryLoad()
    {
        lock (Loading)
        {
            if (Loaded) return true;
            if (!LibraryFiles.TryLoad("airspy", ["airspyhf.dll", "libairspyhf.dll"], out nint lib)) return false;
            nint F(string name) => NativeLibrary.GetExport(lib, "airspyhf_" + name);
            ListDevices = (delegate* unmanaged[Cdecl]<ulong*, int, int>)F("list_devices");
            OpenSerial = (delegate* unmanaged[Cdecl]<nint*, ulong, int>)F("open_sn");
            Close = (delegate* unmanaged[Cdecl]<nint, int>)F("close");
            GetSampleRates = (delegate* unmanaged[Cdecl]<nint, uint*, uint, int>)F("get_samplerates");
            SetSampleRate = (delegate* unmanaged[Cdecl]<nint, uint, int>)F("set_samplerate");
            SetFrequency = (delegate* unmanaged[Cdecl]<nint, uint, int>)F("set_freq");
            SetHfAgc = (delegate* unmanaged[Cdecl]<nint, byte, int>)F("set_hf_agc");
            SetHfAttenuator = (delegate* unmanaged[Cdecl]<nint, byte, int>)F("set_hf_att");
            SetHfLna = (delegate* unmanaged[Cdecl]<nint, byte, int>)F("set_hf_lna");
            Start = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<AirspyCommon.Transfer*, int>, nint, int>)F("start");
            Stop = (delegate* unmanaged[Cdecl]<nint, int>)F("stop");
            return Loaded = true;
        }
    }
}
