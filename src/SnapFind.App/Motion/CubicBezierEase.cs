using System.Windows;
using System.Windows.Media.Animation;

namespace SnapFind.App.Motion;

/// <summary>
/// CSS-style <c>cubic-bezier(x1, y1, x2, y2)</c> easing so SnapFind can use the exact Fluent 2 motion curves.
/// The curve is evaluated directly (EasingMode is pinned to EaseIn so WPF does not mirror it).
/// </summary>
public sealed class CubicBezierEase : EasingFunctionBase
{
    public static readonly DependencyProperty X1Property =
        DependencyProperty.Register(nameof(X1), typeof(double), typeof(CubicBezierEase), new PropertyMetadata(0.0));

    public static readonly DependencyProperty Y1Property =
        DependencyProperty.Register(nameof(Y1), typeof(double), typeof(CubicBezierEase), new PropertyMetadata(0.0));

    public static readonly DependencyProperty X2Property =
        DependencyProperty.Register(nameof(X2), typeof(double), typeof(CubicBezierEase), new PropertyMetadata(1.0));

    public static readonly DependencyProperty Y2Property =
        DependencyProperty.Register(nameof(Y2), typeof(double), typeof(CubicBezierEase), new PropertyMetadata(1.0));

    public CubicBezierEase()
    {
        EasingMode = EasingMode.EaseIn;
    }

    public CubicBezierEase(double x1, double y1, double x2, double y2)
        : this()
    {
        X1 = x1;
        Y1 = y1;
        X2 = x2;
        Y2 = y2;
    }

    public double X1
    {
        get => (double)GetValue(X1Property);
        set => SetValue(X1Property, value);
    }

    public double Y1
    {
        get => (double)GetValue(Y1Property);
        set => SetValue(Y1Property, value);
    }

    public double X2
    {
        get => (double)GetValue(X2Property);
        set => SetValue(X2Property, value);
    }

    public double Y2
    {
        get => (double)GetValue(Y2Property);
        set => SetValue(Y2Property, value);
    }

    protected override double EaseInCore(double normalizedTime)
    {
        if (normalizedTime <= 0) return 0;
        if (normalizedTime >= 1) return 1;

        double x1 = Math.Clamp(X1, 0, 1);
        double x2 = Math.Clamp(X2, 0, 1);
        double t = SolveCurveX(normalizedTime, x1, x2);
        return SampleCurve(t, Y1, Y2);
    }

    protected override Freezable CreateInstanceCore() => new CubicBezierEase();

    private static double SampleCurve(double t, double p1, double p2)
    {
        double c = 3.0 * p1;
        double b = 3.0 * (p2 - p1) - c;
        double a = 1.0 - c - b;
        return ((a * t + b) * t + c) * t;
    }

    private static double SampleDerivative(double t, double p1, double p2)
    {
        double c = 3.0 * p1;
        double b = 3.0 * (p2 - p1) - c;
        double a = 1.0 - c - b;
        return (3.0 * a * t + 2.0 * b) * t + c;
    }

    private static double SolveCurveX(double x, double x1, double x2)
    {
        const double epsilon = 1e-6;

        // Newton-Raphson converges in a handful of steps for well-formed curves.
        double t = x;
        for (int i = 0; i < 8; i++)
        {
            double error = SampleCurve(t, x1, x2) - x;
            if (Math.Abs(error) < epsilon) return t;

            double slope = SampleDerivative(t, x1, x2);
            if (Math.Abs(slope) < epsilon) break;

            t = Math.Clamp(t - error / slope, 0, 1);
        }

        // Bisection fallback for flat regions (e.g. accelerate curves near t = 0).
        double lo = 0;
        double hi = 1;
        t = x;
        for (int i = 0; i < 32; i++)
        {
            double sample = SampleCurve(t, x1, x2);
            if (Math.Abs(sample - x) < epsilon) break;

            if (x > sample) lo = t;
            else hi = t;

            t = (lo + hi) * 0.5;
        }

        return t;
    }
}
