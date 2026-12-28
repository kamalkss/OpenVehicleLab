using System.Windows;
using System.Windows.Media.Animation;

namespace OpenVehicleLab.Desktop.Themes;

/// <summary>Shared motion timings and easing. Nothing overshoots, and Windows' reduced-motion setting is honoured.</summary>
internal static class MotionTokens
{
    public static readonly TimeSpan HoverIn = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan HoverOut = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan Press = TimeSpan.FromMilliseconds(90);
    public static readonly TimeSpan PanelOpen = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan PanelClose = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan SlideIndicator = TimeSpan.FromMilliseconds(240);

    /// <summary>Test hook: forces motion on or off. Null follows Windows.</summary>
    internal static bool? MotionOverride { get; set; }

    /// <summary>Read at the moment of each animation, so a changed Windows setting applies at once.</summary>
    public static bool IsMotionAllowed => MotionOverride ?? SystemParameters.ClientAreaAnimation;

    public static IEasingFunction EaseOut() => new CubicEase { EasingMode = EasingMode.EaseOut };

    public static IEasingFunction EaseInOut() => new CubicEase { EasingMode = EasingMode.EaseInOut };
}
