using System.Numerics;
using RadioLibrary.Dsp;

namespace SpectrumAnalyzer.Engine;

/// <summary>IQ samples to linear power per bin. A carrier of amplitude 1 has the power 1.</summary>
public sealed class PowerSpectrum
{
    private readonly Fft _fft;
    private readonly double[] _window;
    private readonly Complex[] _work;

    public PowerSpectrum(int size, FftWindow window)
    {
        _fft = new Fft(size);
        _window = Fft.Window(window, size);
        double sum = _window.Sum();
        for (int i = 0; i < size; i++) _window[i] /= sum;
        _work = new Complex[size];
        Power = new double[size];
    }

    public int Size => _work.Length;
    /// <summary>Lowest frequency first.</summary>
    public double[] Power { get; }

    /// <param name="iq">I and Q in turn.</param>
    /// <returns>The largest I or Q value: 1 is the limit of the converter.</returns>
    public float Compute(ReadOnlySpan<float> iq)
    {
        float peak = 0;
        for (int i = 0; i < _work.Length; i++)
        {
            float re = iq[2 * i], im = iq[2 * i + 1];
            peak = Math.Max(peak, Math.Max(Math.Abs(re), Math.Abs(im)));
            _work[i] = new Complex(re * _window[i], im * _window[i]);
        }
        _fft.Transform(_work);
        int half = _work.Length / 2;
        for (int i = 0; i < half; i++)
        {
            Power[i] = Square(_work[i + half]);
            Power[i + half] = Square(_work[i]);
        }
        return peak;

        static double Square(Complex c) => c.Real * c.Real + c.Imaginary * c.Imaginary;
    }
}
