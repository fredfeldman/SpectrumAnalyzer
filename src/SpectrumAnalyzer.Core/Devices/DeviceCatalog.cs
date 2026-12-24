using SpectrumAnalyzer.Engine;
using SpectrumAnalyzer.Native;

namespace SpectrumAnalyzer.Devices;

/// <summary>A device that can be opened.</summary>
/// <param name="Id">The same each time, for settings.</param>
public sealed record DeviceEntry(string Id, string Name, Func<IAnalyzerDevice> Open)
{
    public override string ToString() => Name;
}

/// <summary>Finds what is connected.</summary>
public static unsafe class DeviceCatalog
{
    public static DeviceEntry Simulated { get; } = new("simulated", "Simulated radio", () => new IqAnalyzer(new SimulatedRadio()));

    /// <summary>All devices, the simulated one last. Takes up to a few seconds. Not while a device is open.</summary>
    /// <param name="problem">Gets a sentence for each kind of device that could not be looked for.</param>
    public static List<DeviceEntry> Find(Action<string>? problem = null)
    {
        var found = new List<DeviceEntry>();
        Look("bladeRF", () =>
        {
            if (!BladeRfApi.TryLoad()) return;
            foreach (var (serial, product) in BladeRfApi.List())
            {
                if (serial == "ANY") { problem?.Invoke("A bladeRF is in use by another program."); continue; }
                found.Add(new("bladerf:" + serial, $"{product} ({Short(serial)})", () => new IqAnalyzer(new BladeRfRadio(serial))));
            }
        });
        Look("HackRF", () =>
        {
            foreach (string? serial in HackRfApi.List())
            {
                if (serial is null) { problem?.Invoke("A HackRF is in use by another program."); continue; }
                found.Add(new("hackrf:" + serial, $"HackRF ({Short(serial.TrimStart('0'))})", () => new IqAnalyzer(new HackRfRadio(serial))));
            }
        });
        // After the HackRF: its libusb, which comes along, then serves these too.
        Look("RTL-SDR", () =>
        {
            if (!RtlSdrApi.TryLoad()) return;
            foreach (var dongle in RtlSdrApi.List())
            {
                if (dongle.Serial is not { } serial) { problem?.Invoke("An RTL-SDR is in use by another program, or lacks the WinUSB driver, which Zadig installs."); continue; }
                string number = dongle.Copy > 0 ? $"{serial} #{dongle.Copy + 1}" : serial;
                found.Add(new("rtlsdr:" + number, $"{(dongle.IsBlogV4 ? "RTL-SDR Blog V4" : "RTL-SDR")} ({number})", () => new IqAnalyzer(new RtlSdrRadio(serial, dongle.Copy))));
            }
        });
        Look("Airspy", () =>
        {
            if (!AirspyApi.TryLoad()) return;
            foreach (ulong serial in AirspyCommon.List(AirspyApi.ListDevices))
                found.Add(new($"airspy:{serial:X16}", $"Airspy ({serial:X16})", () => new IqAnalyzer(AirspyRadio.Open(serial))));
        });
        Look("Airspy HF+", () =>
        {
            if (!AirspyHfApi.TryLoad()) return;
            foreach (ulong serial in AirspyCommon.List(AirspyHfApi.ListDevices))
                found.Add(new($"airspyhf:{serial:X16}", $"Airspy HF+ ({serial:X16})", () => new IqAnalyzer(AirspyHfRadio.Open(serial))));
        });
        Look("SDRplay", () =>
        {
            if (!SdrplayApi.TryLoad()) return;
            foreach (var (serial, model) in SdrplayApi.List())
                found.Add(new("sdrplay:" + serial, $"SDRplay {model} ({Short(serial)})", () => new IqAnalyzer(new SdrplayRadio(serial))));
        });
        Look("tinySA", () =>
        {
            foreach (string port in TinySa.FindPorts())
                found.Add(new("tinysa:" + port, $"tinySA ({port})", () => new TinySa(new TinySaSerialLink(port))));
        });
        found.Add(Simulated);
        return found;

        void Look(string kind, Action look)
        {
            try { look(); }
            catch (Exception e) when (e is DeviceException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                problem?.Invoke($"{kind}: {e.Message}");
            }
        }
    }

    private static string Short(string serial) => serial.Length > 8 ? serial[..8] : serial;
}
