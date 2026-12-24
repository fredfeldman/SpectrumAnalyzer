using System.Globalization;

namespace SpectrumAnalyzer.Engine;

/// <summary>A signal that came and went.</summary>
/// <param name="Start">In UTC. The trace that first had it began then.</param>
/// <param name="Length">From the beginning of its first trace to the end of its last, so the signal itself can be up to two traces shorter.</param>
/// <param name="Traces">How many traces have it. With one, <paramref name="Length"/> is only the most it can be.</param>
/// <param name="Center">In Hz.</param>
/// <param name="Width">In Hz: has 99 % of its power.</param>
/// <param name="Level">Of its strongest point, in dB.</param>
/// <param name="StepHz">The width of a point of the traces.</param>
public sealed record Burst(DateTime Start, TimeSpan Length, int Traces, double Center, double Width, double Level, double StepHz)
{
    /// <summary>How exactly <see cref="Start"/> is known.</summary>
    public TimeSpan TraceTime => Length / Traces;
}

/// <summary>
/// Finds signals that come and go. Each point of the trace has a usual level, which follows slowly, and a usual flicker.
/// What rises far over both is a burst, until it falls back. When most of the span rises at once, as with the click of a switch,
/// only what stands out of that counts.
/// </summary>
public sealed class BurstDetector
{
    /// <summary>What lasts longer is a steady signal.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(10);
    private const int LearnTraces = 16, LeastTraces = 5;
    private const double Follow = 2; // seconds
    private const float LeastFlicker = 0.5f;
    /// <summary>In Hz. Parts of a signal, such as the two tones of FSK, are at most this far apart.</summary>
    private const double PartGap = 30e3;

    private sealed class Open(int first, int last, DateTime start)
    {
        public int First = first, Last = last, Traces;
        public DateTime Start = start, End;
        public bool Seen;
        public float[] Top = [];
    }

    private readonly List<float[]> _learn = [];
    private readonly List<Open> _open = [];
    private double _learnTime;
    private float[] _usual = [], _flicker = [];
    private float _click; // in dB: how far all of the span has risen in this trace
    private int _clicks; // one after the other
    private SweepFrame? _before;

    /// <summary>In dB: how far a burst rises over the usual level, at least.</summary>
    public double Rise { get; set; } = 10;
    /// <summary>False while it finds out what is usual.</summary>
    public bool Ready => _usual.Length > 0;

    /// <summary>Forgets what is usual, for instance after a change of the gain.</summary>
    public void Reset()
    {
        _learn.Clear();
        _open.Clear();
        _learnTime = _clicks = 0;
        _usual = [];
        _before = null;
    }

    /// <summary>Takes the next whole trace and gives the bursts that ended.</summary>
    public IReadOnlyList<Burst> Add(SweepFrame f)
    {
        if (!f.Complete) return [];
        if (_before is { } b && (b.StartHz != f.StartHz || b.StepHz != f.StepHz || b.Levels.Length != f.Levels.Length || b.Rbw != f.Rbw)) Reset();
        _before = f;
        if (!Ready) { Learn(f); return []; }

        var levels = f.Levels;
        _click = Click(levels);
        _clicks = _click > 0 ? _clicks + 1 : 0;
        // It stays, so it is the new usual level.
        if (_clicks > LearnTraces) { Reset(); return []; }
        foreach (var o in _open) o.Seen = false;
        foreach (var (first, last, strong) in Regions(f))
        {
            var known = _open.Where(o => o.First <= last && o.Last >= first).ToList();
            if (known.Count == 0 && !strong) continue;
            Open open;
            if (known.Count > 0)
            {
                open = known.MinBy(o => o.Start)!;
                foreach (var other in known) if (other != open) Join(open, other);
            }
            else _open.Add(open = new(first, last, f.Time - f.SweepTime));
            Widen(open, Math.Min(open.First, first), Math.Max(open.Last, last));
            for (int i = first; i <= last; i++) open.Top[i - open.First] = Math.Max(open.Top[i - open.First], levels[i]);
            open.End = f.Time;
            if (!open.Seen) open.Traces++;
            open.Seen = true;
        }

        var ended = _open.Where(o => !o.Seen).ToList();
        _open.RemoveAll(o => !o.Seen);
        foreach (var o in _open.Where(o => o.End - o.Start > Longest).ToList())
        {
            for (int i = o.First; i <= o.Last; i++)
                if (float.IsFinite(levels[i])) (_usual[i], _flicker[i]) = (levels[i], Math.Max(_flicker[i], 3));
            _open.Remove(o);
        }
        if (_click == 0) FollowLevels(f);
        return [.. ended.Select(o => Finish(o, f))];
    }

    private void Learn(SweepFrame f)
    {
        _learn.Add(f.Levels);
        _learnTime += f.SweepTime.TotalSeconds;
        if (_learn.Count < LearnTraces && !(_learn.Count >= LeastTraces && _learnTime > 3)) return;
        int points = f.Levels.Length;
        (_usual, _flicker) = (new float[points], new float[points]);
        var values = new float[_learn.Count];
        for (int i = 0; i < points; i++)
        {
            // Medians, so that a burst during this time does no harm.
            for (int k = 0; k < values.Length; k++) values[k] = _learn[k][i];
            float middle = Median(values);
            for (int k = 0; k < values.Length; k++) values[k] = Math.Abs(_learn[k][i] - middle);
            (_usual[i], _flicker[i]) = (middle, Math.Max(LeastFlicker, 1.3f * Median(values)));
        }
        _learn.Clear();

        static float Median(float[] values)
        {
            Array.Sort(values); // NaN comes first
            return values[values.Length / 2];
        }
    }

    // A burst begins at the high limit and lasts to the low one, so that it does not fall apart.
    // A click is over in a moment, so nothing evens it out and its own points differ by much.
    private float High(int i) => _usual[i] + _click + (float)Math.Max(_click > 0 ? Math.Max(Rise, 14) : Rise, 4.5 * _flicker[i]);
    private float Low(int i) => _usual[i] + _click + (float)Math.Max(_click > 0 ? Math.Max(0.6 * Rise, 10) : 0.6 * Rise, 2.5 * _flicker[i]);

    private float Click(float[] levels)
    {
        var over = new List<float>(levels.Length);
        for (int i = 0; i < levels.Length; i++)
            if (levels[i] - _usual[i] is var v && float.IsFinite(v)) over.Add(v);
        if (over.Count == 0) return 0;
        over.Sort();
        float middle = over[over.Count / 2];
        return middle > 1 ? middle : 0;
    }

    private List<(int First, int Last, bool Strong)> Regions(SweepFrame f)
    {
        var levels = f.Levels;
        double span = levels.Length * f.StepHz;
        int gap = (int)Math.Max(2, Math.Max(3 * f.Rbw, Math.Min(PartGap, span / 20)) / f.StepHz);
        var found = new List<(int, int, bool)>();
        int first = -1, last = -1;
        bool strong = false;
        for (int i = 0; i < levels.Length; i++)
        {
            if (!(levels[i] > Low(i))) continue;
            if (first >= 0 && i - last > gap)
            {
                found.Add((first, last, strong));
                (first, strong) = (-1, false);
            }
            if (first < 0) first = i;
            last = i;
            strong |= levels[i] > High(i);
        }
        if (first >= 0) found.Add((first, last, strong));
        return found;
    }

    private void Join(Open into, Open other)
    {
        Widen(into, Math.Min(into.First, other.First), Math.Max(into.Last, other.Last));
        for (int i = other.First; i <= other.Last; i++) into.Top[i - into.First] = Math.Max(into.Top[i - into.First], other.Top[i - other.First]);
        into.Traces = Math.Max(into.Traces, other.Traces);
        into.Seen |= other.Seen;
        _open.Remove(other);
    }

    private static void Widen(Open o, int first, int last)
    {
        if (o.Top.Length > 0 && o.First == first && o.Last == last) return;
        var top = new float[last - first + 1];
        Array.Fill(top, float.NegativeInfinity);
        if (o.Top.Length > 0) o.Top.CopyTo(top, o.First - first);
        (o.First, o.Last, o.Top) = (first, last, top);
    }

    private void FollowLevels(SweepFrame f)
    {
        float weight = (float)Math.Min(0.1, 1 - Math.Exp(-f.SweepTime.TotalSeconds / Follow));
        var busy = _open.OrderBy(o => o.First).ToList();
        int next = 0;
        for (int i = 0; i < _usual.Length; i++)
        {
            while (next < busy.Count && busy[next].Last < i) next++;
            if (next < busy.Count && busy[next].First <= i) { i = busy[next].Last; continue; }
            float v = f.Levels[i];
            if (!float.IsFinite(v)) continue;
            if (!float.IsFinite(_usual[i])) { _usual[i] = v; _flicker[i] = 3; continue; }
            float off = v - _usual[i], most = 3 * _flicker[i] + 1;
            _usual[i] += weight * Math.Min(off, most);
            _flicker[i] = Math.Max(LeastFlicker, _flicker[i] + weight * (Math.Min(Math.Abs(off), most) - _flicker[i]));
        }
    }

    private Burst Finish(Open o, SweepFrame f)
    {
        // Only the power over the usual level belongs to the burst.
        var power = new double[o.Top.Length];
        for (int i = 0; i < power.Length; i++) power[i] = Math.Max(0, Linear(o.Top[i]) - Linear(_usual[o.First + i]));
        double sum = power.Sum(), part = 0;
        int low = -1, high = power.Length - 1;
        for (int i = 0; i < power.Length; i++)
        {
            part += power[i];
            if (low < 0 && part >= 0.005 * sum) low = i;
            if (part >= 0.995 * sum) { high = i; break; }
        }
        double from = f.StartHz + (o.First + Math.Max(0, low)) * f.StepHz, to = f.StartHz + (o.First + high + 1) * f.StepHz;
        return new Burst(o.Start, o.End - o.Start, o.Traces, (from + to) / 2, to - from, o.Top.Max(), f.StepHz);

        static double Linear(float db) => float.IsFinite(db) ? Math.Pow(10, db / 10) : 0;
    }
}

/// <summary>The bursts of about one frequency and width. Often that is one sender, but several can share it.</summary>
public sealed class BurstGroup
{
    private const int Remember = 60;
    private readonly List<DateTime> _starts = [];
    private TimeSpan _traceTime;

    public double Center { get; private set; }
    public double Width { get; private set; }
    public int Count { get; private set; }
    /// <summary>In dB, of the strongest.</summary>
    public double Level { get; private set; } = double.NegativeInfinity;
    public DateTime Last { get; private set; }
    /// <summary>The time from one to the next, when they come regularly.</summary>
    public TimeSpan? Period { get; private set; }

    internal bool Has(Burst b) =>
        Math.Abs(b.Center - Center) <= Math.Max(0.3 * Math.Max(Width, b.Width), 3 * b.StepHz)
        && Math.Max(Width, b.Width) <= 2.5 * Math.Min(Width, b.Width) + 3 * b.StepHz;

    internal void Add(Burst b)
    {
        Count++;
        double weight = 1.0 / Math.Min(Count, 20);
        Center += (b.Center - Center) * weight;
        Width += (b.Width - Width) * weight;
        Level = Math.Max(Level, b.Level);
        if (b.Start > Last) Last = b.Start;
        _traceTime = b.TraceTime > _traceTime ? b.TraceTime : _traceTime;
        _starts.Add(b.Start);
        if (_starts.Count > Remember) _starts.RemoveAt(0);
        Period = PeriodOf(_starts, _traceTime);
    }

    /// <summary>Null unless most of at least 7 times are a whole number of periods apart. A few may be missing, or not belong.</summary>
    /// <param name="traceTime">How exactly the times are known.</param>
    public static TimeSpan? PeriodOf(IReadOnlyList<DateTime> starts, TimeSpan traceTime)
    {
        if (starts.Count < 7) return null;
        double[] times = [.. starts.Order().Select(t => (t - starts[0]).TotalSeconds)];
        double[] steps = [.. times.Zip(times.Skip(1), (a, b) => b - a)];
        double period = steps.Order().ElementAt(steps.Length / 2);
        double off = Math.Max(1.5 * traceTime.TotalSeconds, 0.03 * period);
        // With more freedom than this, anything would look regular.
        if (off > 0.1 * period) return null;
        double sum = 0;
        int fit = 0, periods = 0;
        foreach (double step in steps)
        {
            int count = (int)Math.Round(step / period);
            if (count is < 1 or > 5 || Math.Abs(step - count * period) > off) continue;
            fit++;
            sum += step;
            periods += count;
        }
        return fit >= 0.75 * steps.Length ? TimeSpan.FromSeconds(sum / periods) : null;
    }
}

/// <summary>Sorts bursts by frequency and width.</summary>
public sealed class BurstGroups
{
    private const int Most = 500;
    private readonly List<BurstGroup> _groups = [];

    public IReadOnlyList<BurstGroup> All => _groups;

    /// <param name="dropped">The one that was quiet for longest, when there are too many.</param>
    public BurstGroup Add(Burst b, out BurstGroup? dropped)
    {
        dropped = null;
        var group = _groups.Where(g => g.Has(b)).MinBy(g => Math.Abs(g.Center - b.Center));
        if (group is null)
        {
            if (_groups.Count >= Most) _groups.Remove(dropped = _groups.MinBy(g => g.Last)!);
            _groups.Add(group = new());
        }
        group.Add(b);
        return group;
    }

    public void Clear() => _groups.Clear();

    /// <summary>One line per burst. Numbers have a point in every language, so that other programs can read them.</summary>
    public static void WriteCsv(TextWriter to, IEnumerable<Burst> bursts, string unit)
    {
        to.WriteLine($"Start (UTC),Center (Hz),Width (Hz),Length at most (ms),Traces,Level ({unit})");
        foreach (var b in bursts)
            to.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{b.Start:yyyy-MM-dd HH:mm:ss.fff},{b.Center:0},{b.Width:0},{b.Length.TotalMilliseconds:0},{b.Traces},{b.Level:0.0}"));
    }
}
