using System.Windows;
using System.Windows.Media.Animation;

namespace SnapFind.App.Motion;

/// <summary>
/// Fluent 2 motion tokens (durations + curves) shared by every SnapFind surface, plus the global
/// "should we animate at all" switch that honours both the user preference and Windows' own
/// "Animation effects" accessibility setting.
/// </summary>
public static class MotionTokens
{
    private static bool _userEnabled = true;

    public static Duration Faster { get; } = Ms(100);
    public static Duration Fast { get; } = Ms(150);
    public static Duration Normal { get; } = Ms(200);
    public static Duration Gentle { get; } = Ms(250);
    public static Duration Slow { get; } = Ms(300);
    public static Duration Slower { get; } = Ms(400);

    /// <summary>Strong deceleration: surfaces and highlights arriving on screen.</summary>
    public static IEasingFunction DecelerateMax { get; } = Curve(0.1, 0.9, 0.2, 1.0);

    /// <summary>Gentle deceleration: fades and size changes.</summary>
    public static IEasingFunction DecelerateMid { get; } = Curve(0.0, 0.0, 0.0, 1.0);

    /// <summary>Soft acceleration: elements leaving the screen.</summary>
    public static IEasingFunction AccelerateMin { get; } = Curve(0.8, 0.0, 0.78, 1.0);

    /// <summary>Symmetric ease for cross-fades.</summary>
    public static IEasingFunction EasyEase { get; } = Curve(0.33, 0.0, 0.67, 1.0);

    /// <summary>Point-to-point movement (nav indicator travel).</summary>
    public static IEasingFunction EasyEaseMax { get; } = Curve(0.8, 0.0, 0.2, 1.0);

    /// <summary>Small playful overshoot for "pop" details (badges, icon tiles).</summary>
    public static IEasingFunction Overshoot { get; } = Curve(0.34, 1.56, 0.64, 1.0);

    /// <summary>
    /// True when motion should play: the in-app preference is on and Windows has
    /// "Show animations in Windows" enabled (SPI_GETCLIENTAREAANIMATION).
    /// </summary>
    public static bool IsEnabled => _userEnabled && SystemParameters.ClientAreaAnimation;

    public static void SetUserPreference(bool enabled) => _userEnabled = enabled;

    private static Duration Ms(double milliseconds) => new(TimeSpan.FromMilliseconds(milliseconds));

    private static CubicBezierEase Curve(double x1, double y1, double x2, double y2)
    {
        var ease = new CubicBezierEase(x1, y1, x2, y2);
        ease.Freeze();
        return ease;
    }
}
