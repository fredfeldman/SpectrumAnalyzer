using System.Reflection;
using System.Runtime.InteropServices;

namespace SpectrumAnalyzer.Native;

/// <summary>What the analyzer needs of libhackrf. The library is in the folder native\hackrf of the program.</summary>
internal static unsafe partial class HackRfApi
{
    private const string Lib = "hackrf";

    [StructLayout(LayoutKind.Sequential)]
    public struct Transfer
    {
        public nint Device;
        public byte* Buffer;
        public int BufferLength, ValidLength;
        public nint RxContext, TxContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceList
    {
        public nint* SerialNumbers;
        public int* BoardIds;
        public int* UsbIndex;
        public int Count;
        public nint UsbDevices;
        public int UsbCount;
    }

    static HackRfApi() => NativeLibrary.SetDllImportResolver(typeof(HackRfApi).Assembly, Resolve);

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != Lib) return 0;
        string own = Path.Combine(AppContext.BaseDirectory, "native", "hackrf", "hackrf.dll");
        return File.Exists(own) && NativeLibrary.TryLoad(own, out nint handle) || NativeLibrary.TryLoad(Lib, assembly, path, out handle) ? handle : 0;
    }

    [LibraryImport(Lib)] public static partial int hackrf_init();
    [LibraryImport(Lib)] public static partial int hackrf_exit();
    [LibraryImport(Lib)] private static partial DeviceList* hackrf_device_list();
    [LibraryImport(Lib)] private static partial void hackrf_device_list_free(DeviceList* list);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial int hackrf_open_by_serial(string? serial, out nint device);
    [LibraryImport(Lib)] public static partial int hackrf_close(nint device);
    [LibraryImport(Lib)] public static partial int hackrf_start_rx(nint device, delegate* unmanaged[Cdecl]<Transfer*, int> callback, nint context);
    [LibraryImport(Lib)] private static partial int hackrf_start_rx_sweep(nint device, delegate* unmanaged[Cdecl]<Transfer*, int> callback, nint context);
    [LibraryImport(Lib)] public static partial int hackrf_stop_rx(nint device);
    [LibraryImport(Lib)] public static partial int hackrf_is_streaming(nint device);
    [LibraryImport(Lib)] public static partial int hackrf_set_freq(nint device, ulong hz);
    [LibraryImport(Lib)] public static partial int hackrf_set_sample_rate(nint device, double hz);
    [LibraryImport(Lib)] public static partial int hackrf_set_baseband_filter_bandwidth(nint device, uint hz);
    [LibraryImport(Lib)] public static partial uint hackrf_compute_baseband_filter_bw(uint hz);
    [LibraryImport(Lib)] public static partial int hackrf_set_lna_gain(nint device, uint db);
    [LibraryImport(Lib)] public static partial int hackrf_set_vga_gain(nint device, uint db);
    [LibraryImport(Lib)] public static partial int hackrf_set_amp_enable(nint device, byte on);
    [LibraryImport(Lib)] public static partial int hackrf_init_sweep(nint device, ushort[] startStopMHz, int ranges, uint bytesPerTuning, uint stepHz, uint offsetHz, int style);
    [LibraryImport(Lib)] private static partial nint hackrf_error_name(int code);

    /// <summary>After <see cref="hackrf_init_sweep"/>. Old libraries have no call of their own for this, and then only old firmware sweeps.</summary>
    public static int StartSweep(nint device, delegate* unmanaged[Cdecl]<Transfer*, int> callback, nint context)
    {
        try { return hackrf_start_rx_sweep(device, callback, context); }
        catch (EntryPointNotFoundException) { return hackrf_start_rx(device, callback, context); }
    }

    public static void Check(int result, string action)
    {
        if (result != 0) throw new DeviceException($"HackRF: {action} failed: {Marshal.PtrToStringUTF8(hackrf_error_name(result))} ({result}).");
    }

    /// <summary>Serial numbers. Null for one that another program has open.</summary>
    public static List<string?> List()
    {
        Check(hackrf_init(), "starting the library");
        try
        {
            var found = new List<string?>();
            var list = hackrf_device_list();
            if (list == null) return found;
            for (int i = 0; i < list->Count; i++) found.Add(Marshal.PtrToStringUTF8(list->SerialNumbers[i]));
            hackrf_device_list_free(list);
            return found;
        }
        finally { hackrf_exit(); }
    }
}
