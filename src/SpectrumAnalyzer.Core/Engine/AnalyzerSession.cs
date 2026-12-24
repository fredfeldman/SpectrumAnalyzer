namespace SpectrumAnalyzer.Engine;

/// <summary>
/// Keeps one device open and sweeping on a thread of its own. All members may be used from any thread, and none waits
/// for the device but <see cref="Dispose"/>. Events come on the thread of the device.
/// </summary>
public sealed class AnalyzerSession : IDisposable
{
    private readonly object _lock = new();
    private readonly Thread _thread;
    private AnalyzerSettings? _settings;
    private CancellationTokenSource? _current;
    private bool _single, _closed;

    /// <summary>The device passes to the session, which closes it.</summary>
    public AnalyzerSession(IAnalyzerDevice device)
    {
        Device = device;
        _thread = new Thread(Work) { IsBackground = true, Name = "Analyzer" };
        _thread.Start();
    }

    public IAnalyzerDevice Device { get; }

    public event Action<SweepFrame>? FrameReady;
    /// <summary>The device stopped by an error. The session waits for the next <see cref="Start"/>.</summary>
    public event Action<Exception>? Failed;
    /// <summary>A single sweep is done.</summary>
    public event Action? Finished;

    /// <summary>Sweeps with these settings from now on, also when it already does with others.</summary>
    public void Start(AnalyzerSettings settings, bool single = false)
    {
        lock (_lock)
        {
            (_settings, _single) = (settings, single);
            _current?.Cancel();
            Monitor.PulseAll(_lock);
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _settings = null;
            _current?.Cancel();
        }
    }

    private void Work()
    {
        while (true)
        {
            AnalyzerSettings settings;
            bool single;
            CancellationTokenSource run;
            lock (_lock)
            {
                while (_settings is null && !_closed) Monitor.Wait(_lock);
                if (_closed) return;
                (settings, single) = (_settings!, _single);
                run = _current = new CancellationTokenSource();
            }
            bool done = false;
            try
            {
                Device.Run(settings, frame =>
                {
                    // What still comes after a change is of the old settings.
                    if (run.IsCancellationRequested) return;
                    FrameReady?.Invoke(frame);
                    if (!single || !frame.Complete) return;
                    done = true;
                    run.Cancel();
                }, run.Token);
            }
            catch (Exception e)
            {
                bool wanted;
                lock (_lock) { wanted = !_closed; if (ReferenceEquals(_settings, settings)) _settings = null; }
                if (wanted) Failed?.Invoke(e);
            }
            lock (_lock)
            {
                _current = null;
                run.Dispose();
                if (done && ReferenceEquals(_settings, settings)) _settings = null;
                else done = false;
            }
            if (done) Finished?.Invoke();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_closed) return;
            _closed = true;
            _current?.Cancel();
            Monitor.PulseAll(_lock);
        }
        _thread.Join();
        Device.Dispose();
    }
}
