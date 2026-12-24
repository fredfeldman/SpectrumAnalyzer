// Runs each connected device for a few seconds and tells what it measured. Receives only.
// dotnet run --project tools/HardwareCheck [-- part of a name]
using System.Diagnostics;
using SpectrumAnalyzer;
using SpectrumAnalyzer.Devices;
using SpectrumAnalyzer.Engine;

var spans = new (string Name, AnalyzerSettings Settings)[]
{
    ("Narrow", new(100e6, 100.5e6)),
    ("FM band", new(88e6, 108e6)),
    ("FM band, full bandwidth", new(94e6, 100e6, FullBandwidth: true)),
    ("1 GHz", new(100e6, 1100e6)),
    ("Whole range", new(0, 0)),
};
foreach (var entry in DeviceCatalog.Find(p => Console.WriteLine("! " + p)))
{
    if (args.Length > 0 ? !entry.Name.Contains(args[0], StringComparison.OrdinalIgnoreCase) : entry == DeviceCatalog.Simulated) continue;
    Console.WriteLine($"== {entry.Name}");
    try
    {
        using var device = entry.Open();
        Console.WriteLine($"   {device.Name}, {device.MinHz / 1e6:0.###} to {device.MaxHz / 1e6:0} MHz; {string.Join("; ", device.Gains.Select(g => $"{g.Name} {g.Minimum:0}..{g.Maximum:0}"))}; {string.Join(", ", device.Inputs)}");
        foreach (var (name, wanted) in spans)
        {
            var settings = wanted.Stop == 0 ? new AnalyzerSettings(device.MinHz, device.MaxHz) : wanted;
            SweepFrame? last = null;
            int complete = 0, partial = 0;
            bool overload = false;
            var time = Stopwatch.StartNew();
            double first = 0;
            using var stop = new CancellationTokenSource(name == "Whole range" ? 8000 : 5000);
            try
            {
                device.Run(settings, f =>
                {
                    if (!f.Complete) { partial++; if (complete == 0) last = f; return; }
                    if (complete++ == 0) first = time.Elapsed.TotalSeconds;
                    overload |= f.Overload;
                    last = f;
                    if (name == "Whole range" && complete == 3) stop.Cancel();
                }, stop.Token);
            }
            catch (DeviceException e) { Console.WriteLine($"   {name}: FAILED: {e.Message}"); continue; }
            if (last is null) { Console.WriteLine($"   {name}: no trace"); continue; }
            var levels = last.Levels.Where(v => !float.IsNaN(v)).Order().ToArray();
            string peaks = string.Join(", ", Measure.Peaks(last, 12, 5).Select(i => $"{last.FrequencyAt(i) / 1e6:0.###} ({last.Levels[i]:0})"));
            Console.WriteLine($"   {name}: {complete} traces, {partial} partial, first after {first:0.00} s, sweep {last.SweepTime.TotalMilliseconds:0} ms, RBW {last.Rbw / 1e3:0.##} kHz, {last.Method}{(overload ? ", OVERLOAD" : "")}");
            Console.WriteLine($"      quarter {levels[levels.Length / 4]:0.0}, middle {levels[levels.Length / 2]:0.0}, top {levels[^1]:0.0}, missing {last.Levels.Length - levels.Length}; peaks MHz: {peaks}");
        }
    }
    catch (DeviceException e) { Console.WriteLine("   FAILED: " + e.Message); }
}
