using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using RadioLibrary.Dsp;
using SpectrumAnalyzer.Engine;

namespace SpectrumAnalyzer.Devices;

/// <summary>The bytes to and from a tinySA. Tests put a simulated one here.</summary>
public interface ITinySaLink : IDisposable
{
    void Write(string text);
    /// <returns>The number of bytes read. 0 when none came within a short time.</returns>
    int Read(byte[] buffer);
}

internal sealed class TinySaSerialLink : ITinySaLink
{
    private readonly SerialPort _port;

    public TinySaSerialLink(string name)
    {
        // USB: the baud rate has no meaning.
        _port = new SerialPort(name, 115200) { ReadTimeout = 50, WriteTimeout = 2000, DtrEnable = true, RtsEnable = true, ReadBufferSize = 1 << 16 };
        try { _port.Open(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _port.Dispose();
            throw new DeviceException($"The tinySA on {name} is not free. Close other programs that use it, and check its cable.", e);
        }
    }

    public void Write(string text) => Guard(() => { _port.Write(text); return 0; });

    public int Read(byte[] buffer) => Guard(() =>
    {
        try { return _port.Read(buffer, 0, buffer.Length); }
        catch (TimeoutException) { return 0; }
    });

    private static T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException)
        {
            throw new DeviceException("The tinySA is gone. Check its cable, and that it is on.", e);
        }
    }

    public void Dispose()
    {
        try { _port.Dispose(); } catch (IOException) { }
    }
}

/// <summary>
/// tinySA Ultra, and the first tinySA with its low input. It sweeps by itself and gives levels in dBm, so there are no
/// IQ samples. The commands are those of tinysa.org/wiki/pmwiki.php?n=Main.USBInterface and sa_cmd.c of its firmware.
/// </summary>
public sealed partial class TinySa : IAnalyzerDevice
{
    private const string Prompt = "ch> ";
    /// <summary>The filters, in kHz.</summary>
    private static readonly double[] UltraRbw = [0.2, 1, 3, 10, 30, 100, 300, 600, 850], BasicRbw = [3, 10, 30, 100, 300, 600];
    private const int MaxSweepPoints = 10000;

    private readonly ITinySaLink _link;
    private readonly ConcurrentDictionary<string, string> _pending = new();
    private readonly byte[] _buffer = new byte[4096];
    private readonly Queue<byte> _bytes = new();
    private readonly bool _ultra;
    private readonly double _zero;

    public TinySa(ITinySaLink link)
    {
        _link = link;
        try
        {
            // An empty line ends what another program may have left half typed.
            Command("");
            string version = Command("version");
            if (!version.Contains("tinySA", StringComparison.OrdinalIgnoreCase)) throw new DeviceException("The device on this port is no tinySA.");
            _ultra = version.Contains("tinySA4", StringComparison.OrdinalIgnoreCase);
            Name = _ultra ? "tinySA Ultra" : "tinySA";
            // The later hardware has another synthesizer that goes higher.
            MaxHz = !_ultra ? 350e6 : version.Contains("max2871", StringComparison.OrdinalIgnoreCase) ? 7.3e9 : 5.3e9;
            // What scanraw adds to its levels. The user can change it, so ask.
            var zero = ZeroReply().Match(Command("zero"));
            _zero = zero.Success ? double.Parse(zero.Groups[1].Value, CultureInfo.InvariantCulture) : _ultra ? 174 : 128;
            Command("abort on");
            // Above 800 MHz it needs its ultra mode.
            if (_ultra) Command("ultra on");
        }
        catch { link.Dispose(); throw; }

        var gains = new List<GainControl> { new("Attenuation", -1, 31, 1, -1, v => v < 0 ? "Automatic" : $"{v:0} dB") };
        if (_ultra) gains.Add(new("LNA", 0, 1, 1, 0, v => v > 0 ? "On" : "Off"));
        Gains = gains;
    }

    [GeneratedRegex(@"(\d+)\s*dBm")] private static partial Regex ZeroReply();

    public string Name { get; }
    public double MinHz => 100e3;
    public double MaxHz { get; }
    public string LevelUnit => "dBm";
    public IReadOnlyList<GainControl> Gains { get; }
    public IReadOnlyList<string> Inputs => [];
    public void SetInput(int index) { }

    public void SetGain(int index, double value)
    {
        if (index == 0) _pending["attenuate"] = value < 0 ? "auto" : $"{value:0}";
        else _pending["lna"] = value > 0 ? "on" : "off";
    }

    /// <summary>The filter and the number of points for a sweep. Points are never further apart than the filter is wide, so that no signal is missed.</summary>
    internal static (double RbwKHz, int Points) PlanFor(AnalyzerSettings s, bool ultra)
    {
        var filters = ultra ? UltraRbw : BasicRbw;
        double want = (s.Rbw > 0 ? s.Rbw : s.Span / 300) / 1e3;
        double least = s.Span / MaxSweepPoints / 1e3;
        // The nearest filter that is not wider than asked, as with the radios.
        double rbw = filters.Where(f => f <= want).DefaultIfEmpty(filters[0]).Max();
        if (rbw < least) rbw = filters.Where(f => f >= least).DefaultIfEmpty(filters[^1]).Min();
        return (rbw, (int)Math.Clamp(Math.Ceiling(s.Span / (rbw * 1e3) * 1.5), 30, MaxSweepPoints));
    }

    public void Run(AnalyzerSettings s, Action<SweepFrame> sink, CancellationToken stop)
    {
        var (rbw, points) = PlanFor(s, _ultra);
        // The device steps by whole Hz.
        long start = (long)Math.Round(s.Start), step = Math.Max(1, (long)((s.Stop - s.Start) / points));
        string scan = string.Create(CultureInfo.InvariantCulture, $"scanraw {start} {start + step * points} {points}");
        Command(string.Create(CultureInfo.InvariantCulture, $"rbw {rbw}"));

        var levels = new float[points];
        Array.Fill(levels, float.NaN);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                foreach (string name in _pending.Keys)
                    if (_pending.TryRemove(name, out string? value)) Command($"{name} {value}");
                Sweep();
            }
        }
        finally { Resume(); }

        void Sweep()
        {
            Stopwatch time = Stopwatch.StartNew(), shown = Stopwatch.StartNew(), silence = Stopwatch.StartNew();
            Send(scan);
            while (Next(silence, stop) is var b && b != '{')
            {
                if (b < 0) { Abort(); return; }
            }
            for (int i = 0; i < points; i++)
            {
                int mark = Next(silence, stop);
                if (mark < 0) { Abort(); return; }
                if (mark == '}') break; // stopped at the device
                int low = Next(silence, stop), high = Next(silence, stop);
                if (high < 0) { Abort(); return; }
                if (mark != 'x') throw new DeviceException("The tinySA sent something unexpected. Turn it off and on again.");
                levels[i] = (float)((low | high << 8) / 32.0 - _zero);
                if (shown.Elapsed <= IqAnalyzer.PartialTime) continue;
                Show(false);
                shown.Restart();
            }
            ReadToPrompt(2000);
            Show(true);

            void Show(bool complete) => sink(new SweepFrame
            {
                // A level was measured at its frequency, so that is the middle of the point.
                Levels = (float[])levels.Clone(), StartHz = start - step / 2.0, StepHz = step, Rbw = rbw * 1e3,
                Complete = complete, SweepTime = time.Elapsed, Method = $"tinySA sweep, {points} points",
            });
        }
    }

    /// <summary>Stops a scan, and reads what is still on its way.</summary>
    private void Abort()
    {
        _link.Write("abort\r");
        if (!TryReadToPrompt(3000, out _)) throw new DeviceException("The tinySA does not stop. Turn it off and on again.");
        // The scan and the abort may each give a prompt.
        TryReadToPrompt(150, out _);
    }

    private void Resume()
    {
        try { Command("resume"); }
        catch (DeviceException) { } // what went wrong before says more
    }

    // ── Bytes ──

    /// <returns>-1 when stopped.</returns>
    private int Next(Stopwatch silence, CancellationToken stop)
    {
        while (_bytes.Count == 0)
        {
            if (stop.IsCancellationRequested) return -1;
            if (Fill()) silence.Restart();
            else if (silence.ElapsedMilliseconds > 10000) throw new DeviceException("The tinySA does not answer. Check that no menu or keypad is open on it.");
        }
        return _bytes.Dequeue();
    }

    private bool Fill()
    {
        int n = _link.Read(_buffer);
        for (int i = 0; i < n; i++) _bytes.Enqueue(_buffer[i]);
        return n > 0;
    }

    private void Send(string command)
    {
        _bytes.Clear();
        _link.Write(command + "\r");
    }

    private string Command(string command)
    {
        Send(command);
        return ReadToPrompt(2000);
    }

    private string ReadToPrompt(int timeoutMs) =>
        TryReadToPrompt(timeoutMs, out string text) ? text : throw new DeviceException("The tinySA does not answer. Check that it is on.");

    private bool TryReadToPrompt(int timeoutMs, out string text)
    {
        var reply = new StringBuilder();
        var time = Stopwatch.StartNew();
        while (true)
        {
            while (_bytes.TryDequeue(out byte b))
            {
                reply.Append((char)b);
                if (b != ' ' || reply.Length < Prompt.Length || reply.ToString(reply.Length - Prompt.Length, Prompt.Length) != Prompt) continue;
                text = reply.ToString();
                return true;
            }
            if (!Fill() && time.ElapsedMilliseconds > timeoutMs) { text = reply.ToString(); return false; }
        }
    }

    public void Dispose() => _link.Dispose();

    // ── Ports ──

    /// <summary>
    /// Serial ports with the USB ids of a tinySA, from the registry. The first id came with firmware 1.4-273. The second is
    /// shared with the NanoVNA and others, so opening one still asks for the name. No other port is touched.
    /// </summary>
    public static List<string> FindPorts()
    {
        var present = SerialPort.GetPortNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<string>();
        using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
        foreach (string id in usb?.GetSubKeyNames() ?? [])
        {
            if (!id.StartsWith("VID_1781&PID_0A44", StringComparison.OrdinalIgnoreCase) && !id.StartsWith("VID_0483&PID_5740", StringComparison.OrdinalIgnoreCase)) continue;
            using var kind = usb!.OpenSubKey(id);
            foreach (string instance in kind?.GetSubKeyNames() ?? [])
            {
                using var parameters = kind!.OpenSubKey(instance + @"\Device Parameters");
                if (parameters?.GetValue("PortName") is string port && present.Contains(port) && !found.Contains(port)) found.Add(port);
            }
        }
        return found;
    }
}
