using System.Runtime.InteropServices;

namespace SpectrumAnalyzer.Native;

/// <summary>What the analyzer needs of librtlsdr.</summary>
internal static unsafe class RtlSdrApi
{
    /// <summary>As librtlsdr counts them.</summary>
    public enum Tuner { Unknown, E4000, FC0012, FC0013, FC2580, R820T, R828D }

    public static delegate* unmanaged[Cdecl]<uint> GetDeviceCount;
    /// <summary>Index, manufacturer, product, serial. Each text has room for 256 bytes.</summary>
    public static delegate* unmanaged[Cdecl]<uint, byte*, byte*, byte*, int> GetUsbStrings;
    public static delegate* unmanaged[Cdecl]<nint*, uint, int> Open;
    public static delegate* unmanaged[Cdecl]<nint, int> Close;
    public static delegate* unmanaged[Cdecl]<nint, uint, int> SetCenterFreq;
    public static delegate* unmanaged[Cdecl]<nint, uint, int> SetSampleRate;
    public static delegate* unmanaged[Cdecl]<nint, Tuner> GetTunerType;
    /// <summary>In tenths of a dB. Without a place to put them it gives their number.</summary>
    public static delegate* unmanaged[Cdecl]<nint, int*, int> GetTunerGains;
    public static delegate* unmanaged[Cdecl]<nint, int, int> SetTunerGainMode;
    public static delegate* unmanaged[Cdecl]<nint, int, int> SetTunerGain;
    public static delegate* unmanaged[Cdecl]<nint, int, int> SetAgcMode;
    public static delegate* unmanaged[Cdecl]<nint, int> ResetBuffer;
    /// <summary>Returns when cancelled, or when the device is gone.</summary>
    public static delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<byte*, uint, nint, void>, nint, uint, uint, int> ReadAsync;
    public static delegate* unmanaged[Cdecl]<nint, int> CancelAsync;

    private static readonly object Loading = new();
    internal static bool Loaded;

    /// <returns>False when the library is not on this computer.</returns>
    public static bool TryLoad()
    {
        lock (Loading)
        {
            if (Loaded) return true;
            if (!LibraryFiles.TryLoad("rtlsdr", ["rtlsdr.dll", "librtlsdr.dll"], out nint lib)) return false;
            nint F(string name) => NativeLibrary.GetExport(lib, "rtlsdr_" + name);
            GetDeviceCount = (delegate* unmanaged[Cdecl]<uint>)F("get_device_count");
            GetUsbStrings = (delegate* unmanaged[Cdecl]<uint, byte*, byte*, byte*, int>)F("get_device_usb_strings");
            Open = (delegate* unmanaged[Cdecl]<nint*, uint, int>)F("open");
            Close = (delegate* unmanaged[Cdecl]<nint, int>)F("close");
            SetCenterFreq = (delegate* unmanaged[Cdecl]<nint, uint, int>)F("set_center_freq");
            SetSampleRate = (delegate* unmanaged[Cdecl]<nint, uint, int>)F("set_sample_rate");
            GetTunerType = (delegate* unmanaged[Cdecl]<nint, Tuner>)F("get_tuner_type");
            GetTunerGains = (delegate* unmanaged[Cdecl]<nint, int*, int>)F("get_tuner_gains");
            SetTunerGainMode = (delegate* unmanaged[Cdecl]<nint, int, int>)F("set_tuner_gain_mode");
            SetTunerGain = (delegate* unmanaged[Cdecl]<nint, int, int>)F("set_tuner_gain");
            SetAgcMode = (delegate* unmanaged[Cdecl]<nint, int, int>)F("set_agc_mode");
            ResetBuffer = (delegate* unmanaged[Cdecl]<nint, int>)F("reset_buffer");
            ReadAsync = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<byte*, uint, nint, void>, nint, uint, uint, int>)F("read_async");
            CancelAsync = (delegate* unmanaged[Cdecl]<nint, int>)F("cancel_async");
            return Loaded = true;
        }
    }

    public static void Check(int result, string action)
    {
        if (result < 0) throw new DeviceException($"RTL-SDR: {action} failed ({result}).");
    }

    /// <summary>A dongle. Many have the same serial number, so <paramref name="Copy"/> counts those with an equal one, from 0.</summary>
    /// <param name="Serial">Null when it cannot be opened.</param>
    public sealed record Dongle(uint Index, string Maker, string Product, string? Serial, int Copy)
    {
        /// <summary>Its library receives HF through a converter on the board.</summary>
        public bool IsBlogV4 => Maker == "RTLSDRBlog" && Product.StartsWith("Blog V4", StringComparison.Ordinal);
    }

    public static List<Dongle> List()
    {
        var found = new List<Dongle>();
        uint count = GetDeviceCount();
        byte* maker = stackalloc byte[256], product = stackalloc byte[256], serial = stackalloc byte[256];
        for (uint i = 0; i < count; i++)
        {
            maker[0] = product[0] = serial[0] = 0;
            if (GetUsbStrings(i, maker, product, serial) != 0) { found.Add(new(i, "", "", null, 0)); continue; }
            string id = Text(serial);
            found.Add(new(i, Text(maker), Text(product), id, found.Count(d => d.Serial == id)));
        }
        return found;

        static string Text(byte* p) => Marshal.PtrToStringUTF8((nint)p) ?? "";
    }
}
