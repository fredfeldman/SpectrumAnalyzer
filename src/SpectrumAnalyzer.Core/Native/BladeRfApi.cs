using System.Runtime.InteropServices;
using System.Text;

namespace SpectrumAnalyzer.Native;

/// <summary>What the analyzer needs of libbladeRF 2, which comes with Nuand's installer.</summary>
internal static unsafe class BladeRfApi
{
    public const int FormatSc16Q11 = 0, GainManual = 1, ErrorTimeout = -6, ErrorNoDevice = -7;

    [StructLayout(LayoutKind.Sequential)]
    public struct Range { public long Min, Max, Step; public float Scale; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo
    {
        public int Backend;
        public fixed byte Serial[33];
        public byte Bus, Address;
        public uint Instance;
        public fixed byte Manufacturer[33], Product[33];
    }

    public static delegate* unmanaged[Cdecl]<nint*, byte*, int> Open;
    public static delegate* unmanaged[Cdecl]<nint, void> Close;
    private static delegate* unmanaged[Cdecl]<DeviceInfo**, int> _getDeviceList;
    private static delegate* unmanaged[Cdecl]<DeviceInfo*, void> _freeDeviceList;
    public static delegate* unmanaged[Cdecl]<nint, byte*> GetBoardName;
    public static delegate* unmanaged[Cdecl]<nint, int> DeviceSpeed;
    public static delegate* unmanaged[Cdecl]<nint, int, ulong, int> SetFrequency;
    public static delegate* unmanaged[Cdecl]<nint, int, uint, uint*, int> SetSampleRate;
    public static delegate* unmanaged[Cdecl]<nint, int, uint, uint*, int> SetBandwidth;
    public static delegate* unmanaged[Cdecl]<nint, int, int, int> SetGain;
    public static delegate* unmanaged[Cdecl]<nint, int, int, int> SetGainMode;
    public static delegate* unmanaged[Cdecl]<nint, int, Range**, int> GetGainRange;
    public static delegate* unmanaged[Cdecl]<nint, int, Range**, int> GetFrequencyRange;
    public static delegate* unmanaged[Cdecl]<nint, int, int, uint, uint, uint, uint, int> SyncConfig;
    public static delegate* unmanaged[Cdecl]<nint, void*, uint, void*, uint, int> SyncRx;
    public static delegate* unmanaged[Cdecl]<nint, int, byte, int> EnableModule;
    private static delegate* unmanaged[Cdecl]<int, byte*> _strError;

    private static readonly object Loading = new();
    private static bool _loaded;

    /// <returns>False when Nuand's software is not installed.</returns>
    public static bool TryLoad()
    {
        lock (Loading)
        {
            if (_loaded) return true;
            string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "bladeRF", "x64", "bladeRF.dll");
            if (!NativeLibrary.TryLoad("bladeRF.dll", out nint lib) && !NativeLibrary.TryLoad(installed, out lib)) return false;
            nint F(string name) => NativeLibrary.GetExport(lib, "bladerf_" + name);
            Open = (delegate* unmanaged[Cdecl]<nint*, byte*, int>)F("open");
            Close = (delegate* unmanaged[Cdecl]<nint, void>)F("close");
            _getDeviceList = (delegate* unmanaged[Cdecl]<DeviceInfo**, int>)F("get_device_list");
            _freeDeviceList = (delegate* unmanaged[Cdecl]<DeviceInfo*, void>)F("free_device_list");
            GetBoardName = (delegate* unmanaged[Cdecl]<nint, byte*>)F("get_board_name");
            DeviceSpeed = (delegate* unmanaged[Cdecl]<nint, int>)F("device_speed");
            SetFrequency = (delegate* unmanaged[Cdecl]<nint, int, ulong, int>)F("set_frequency");
            SetSampleRate = (delegate* unmanaged[Cdecl]<nint, int, uint, uint*, int>)F("set_sample_rate");
            SetBandwidth = (delegate* unmanaged[Cdecl]<nint, int, uint, uint*, int>)F("set_bandwidth");
            SetGain = (delegate* unmanaged[Cdecl]<nint, int, int, int>)F("set_gain");
            SetGainMode = (delegate* unmanaged[Cdecl]<nint, int, int, int>)F("set_gain_mode");
            GetGainRange = (delegate* unmanaged[Cdecl]<nint, int, Range**, int>)F("get_gain_range");
            GetFrequencyRange = (delegate* unmanaged[Cdecl]<nint, int, Range**, int>)F("get_frequency_range");
            SyncConfig = (delegate* unmanaged[Cdecl]<nint, int, int, uint, uint, uint, uint, int>)F("sync_config");
            SyncRx = (delegate* unmanaged[Cdecl]<nint, void*, uint, void*, uint, int>)F("sync_rx");
            EnableModule = (delegate* unmanaged[Cdecl]<nint, int, byte, int>)F("enable_module");
            _strError = (delegate* unmanaged[Cdecl]<int, byte*>)F("strerror");
            ((delegate* unmanaged[Cdecl]<int, void>)F("log_set_verbosity"))(4); // errors only
            return _loaded = true;
        }
    }

    public static string TextOf(int code) => $"{Marshal.PtrToStringUTF8((nint)_strError(code))} ({code})";

    public static void Check(int result, string action)
    {
        if (result < 0) throw new DeviceException($"bladeRF: {action} failed: {TextOf(result)}.");
    }

    public static (double Min, double Max) RangeOf(delegate* unmanaged[Cdecl]<nint, int, Range**, int> get, nint device, int channel, double min, double max)
    {
        Range* r = null;
        return get(device, channel, &r) < 0 || r == null ? (min, max) : (r->Min * (double)r->Scale, r->Max * (double)r->Scale);
    }

    /// <summary>Serial and product. A board that another program has open has the serial "ANY".</summary>
    public static List<(string Serial, string Product)> List()
    {
        var found = new List<(string, string)>();
        DeviceInfo* list = null;
        int count = _getDeviceList(&list);
        for (int i = 0; i < count; i++) found.Add((Text(list[i].Serial), Text(list[i].Product)));
        if (count > 0) _freeDeviceList(list);
        return found;

        static string Text(byte* p)
        {
            int n = 0;
            while (n < 33 && p[n] != 0) n++;
            return Encoding.ASCII.GetString(p, n);
        }
    }
}
