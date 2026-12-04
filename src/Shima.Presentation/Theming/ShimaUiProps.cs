using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Shima.Presentation.Theming;

/// <summary>
/// Attached properties supporting reduced-motion toggle switch knob transitions
/// and grouped vector-icon navigation items without breaking ListBoxItem AutomationIds.
/// </summary>
public static class ShimaUiProps
{
    private const double ToggleTravelDip = 18.0;
    private static readonly TimeSpan ToggleDuration = TimeSpan.FromMilliseconds(140);

    public static readonly DependencyProperty IsReducedMotionProperty =
        DependencyProperty.RegisterAttached(
            "IsReducedMotion",
            typeof(bool),
            typeof(ShimaUiProps),
            new FrameworkPropertyMetadata(
                false,
                FrameworkPropertyMetadataOptions.Inherits,
                OnIsReducedMotionChanged));

    public static bool GetIsReducedMotion(DependencyObject obj) =>
        (bool)obj.GetValue(IsReducedMotionProperty);

    public static void SetIsReducedMotion(DependencyObject obj, bool value) =>
        obj.SetValue(IsReducedMotionProperty, value);

    public static readonly DependencyProperty AnimateToggleSwitchProperty =
        DependencyProperty.RegisterAttached(
            "AnimateToggleSwitch",
            typeof(bool),
            typeof(ShimaUiProps),
            new PropertyMetadata(false, OnAnimateToggleSwitchChanged));

    public static bool GetAnimateToggleSwitch(DependencyObject obj) =>
        (bool)obj.GetValue(AnimateToggleSwitchProperty);

    public static void SetAnimateToggleSwitch(DependencyObject obj, bool value) =>
        obj.SetValue(AnimateToggleSwitchProperty, value);

    public static readonly DependencyProperty GroupHeaderProperty =
        DependencyProperty.RegisterAttached(
            "GroupHeader",
            typeof(string),
            typeof(ShimaUiProps),
            new PropertyMetadata(null));

    public static string? GetGroupHeader(DependencyObject obj) =>
        (string?)obj.GetValue(GroupHeaderProperty);

    public static void SetGroupHeader(DependencyObject obj, string? value) =>
        obj.SetValue(GroupHeaderProperty, value);

    public static readonly DependencyProperty GroupHeaderTopMarginProperty =
        DependencyProperty.RegisterAttached(
            "GroupHeaderTopMargin",
            typeof(Thickness),
            typeof(ShimaUiProps),
            new PropertyMetadata(new Thickness(0, 16, 0, 8)));

    public static Thickness GetGroupHeaderTopMargin(DependencyObject obj) =>
        (Thickness)obj.GetValue(GroupHeaderTopMarginProperty);

    public static void SetGroupHeaderTopMargin(DependencyObject obj, Thickness value) =>
        obj.SetValue(GroupHeaderTopMarginProperty, value);

    public static readonly DependencyProperty IconGeometryProperty =
        DependencyProperty.RegisterAttached(
            "IconGeometry",
            typeof(Geometry),
            typeof(ShimaUiProps),
            new PropertyMetadata(null));

    public static Geometry? GetIconGeometry(DependencyObject obj) =>
        (Geometry?)obj.GetValue(IconGeometryProperty);

    public static void SetIconGeometry(DependencyObject obj, Geometry? value) =>
        obj.SetValue(IconGeometryProperty, value);

    private static void OnAnimateToggleSwitchChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ToggleButton toggle)
        {
            return;
        }

        if ((bool)e.NewValue)
        {
            toggle.Loaded += OnToggleLoaded;
            toggle.Checked += OnToggleStateChanged;
            toggle.Unchecked += OnToggleStateChanged;
        }
        else
        {
            toggle.Loaded -= OnToggleLoaded;
            toggle.Checked -= OnToggleStateChanged;
            toggle.Unchecked -= OnToggleStateChanged;
        }
    }

    private static void OnIsReducedMotionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ToggleButton toggle && GetAnimateToggleSwitch(toggle))
        {
            SyncToggleKnob(toggle, immediate: true);
        }
    }

    private static void OnToggleLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton toggle)
        {
            SyncToggleKnob(toggle, immediate: true);
        }
    }

    private static void OnToggleStateChanged(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton toggle)
        {
            SyncToggleKnob(toggle, immediate: !toggle.IsLoaded || GetIsReducedMotion(toggle));
        }
    }

    internal static void SyncToggleKnob(ToggleButton toggle, bool immediate)
    {
        toggle.ApplyTemplate();
        if (toggle.Template?.FindName("KnobTranslate", toggle) is not TranslateTransform knob)
        {
            return;
        }

        var targetX = toggle.IsChecked == true ? ToggleTravelDip : 0.0;
        if (immediate || GetIsReducedMotion(toggle))
        {
            knob.BeginAnimation(TranslateTransform.XProperty, null);
            knob.X = targetX;
            return;
        }

        var anim = new DoubleAnimation(targetX, ToggleDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        knob.BeginAnimation(TranslateTransform.XProperty, anim);
    }
}
