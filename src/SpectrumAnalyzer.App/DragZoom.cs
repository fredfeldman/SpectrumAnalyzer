using System.Windows;
using System.Windows.Input;
using RadioLibrary;
using DragAction = RadioLibrary.DragAction;

namespace SpectrumAnalyzer.App;

/// <summary>
/// Dragging across a display chooses a range. With Shift it moves a view that is zoomed by the wheel, as the display does by itself.
/// Esc gives up.
/// </summary>
internal sealed class DragZoom
{
    /// <summary>A shorter drag is a click with an unsteady hand.</summary>
    private const double Least = 8;

    private readonly RfDisplay _display;
    private readonly Action<double, double> _show, _choose;
    private readonly Action _hide;
    private double _from = double.NaN;
    private bool _choosing;

    /// <param name="show">Gets the range while the mouse moves.</param>
    /// <param name="hide">There is no range any more.</param>
    /// <param name="choose">Gets the range when the button goes up.</param>
    public DragZoom(RfDisplay display, Action<double, double> show, Action hide, Action<double, double> choose)
    {
        (_display, _show, _hide, _choose) = (display, show, hide, choose);
        display.PreviewMouseLeftButtonDown += (_, e) => Press(e.GetPosition(display), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        display.PreviewMouseMove += (_, e) => Move(e.GetPosition(display));
        display.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!Release(e.GetPosition(display))) return;
            // Else the display takes it for a click.
            e.Handled = true;
            display.ReleaseMouseCapture();
        };
        display.LostMouseCapture += (_, _) => Cancel();
        display.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !_choosing) return;
            e.Handled = true;
            Cancel();
            display.ReleaseMouseCapture();
        };
    }

    internal void Press(Point p, bool shift)
    {
        _display.DragAction = shift ? DragAction.Pan : DragAction.None;
        _from = !shift && _display.PlotArea.Contains(p) ? p.X : double.NaN;
        _choosing = false;
    }

    internal void Move(Point p)
    {
        if (double.IsNaN(_from) || !_choosing && Math.Abs(p.X - _from) < Least) return;
        _choosing = true;
        var (start, stop) = RangeTo(p);
        _show(start, stop);
    }

    /// <returns>False for a click.</returns>
    internal bool Release(Point p)
    {
        if (!_choosing) { _from = double.NaN; return false; }
        var (start, stop) = RangeTo(p);
        Cancel();
        // Back to where it began: the user thought better of it.
        if (_display.PositionOf(stop) - _display.PositionOf(start) >= Least) _choose(start, stop);
        return true;
    }

    private void Cancel()
    {
        if (_choosing) _hide();
        (_from, _choosing) = (double.NaN, false);
    }

    private (double Start, double Stop) RangeTo(Point p)
    {
        var plot = _display.PlotArea;
        double a = _display.FrequencyAt(_from), b = _display.FrequencyAt(Math.Clamp(p.X, plot.Left, plot.Right));
        return (Math.Min(a, b), Math.Max(a, b));
    }
}
