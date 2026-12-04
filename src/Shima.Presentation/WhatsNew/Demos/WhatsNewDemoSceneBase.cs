using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Shima.Presentation.WhatsNew.Demos;

/// <summary>
/// Shared base UserControl for all 6 What's New live demo scenes:
/// ensures ThemeTokens.xaml availability in headless captures, manages zero-idle-CPU live timer lifecycle,
/// honors Reduced Motion with static hero keyframes, and exposes deterministic SeekToTime(double).
/// </summary>
public abstract class WhatsNewDemoSceneBase : UserControl, IWhatsNewDemoScene
{
    private static readonly Uri ThemeTokensUri = new(
        "pack://application:,,,/Shima.Presentation;component/Theming/ThemeTokens.xaml",
        UriKind.Absolute);

    private readonly DispatcherTimer _loopTimer;
    private long _loopStartTimestamp;
    private bool _wantsLiveLoop;
    private bool _isReducedMotion;

    protected WhatsNewDemoSceneBase()
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        EnsureThemeTokensLoaded();

        _loopTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _loopTimer.Tick += OnLoopTimerTick;

        Loaded += (_, _) =>
        {
            if (_wantsLiveLoop)
            {
                SyncLoopTimerState();
            }
        };
        Unloaded += (_, _) => _loopTimer.Stop();
        IsVisibleChanged += (_, _) => SyncLoopTimerState();
    }

    public abstract string Slug { get; }

    public abstract double DurationSeconds { get; }

    public abstract double HeroKeyframeSeconds { get; }

    public bool IsLiveLoopRunning => _loopTimer.IsEnabled;

    public bool IsReducedMotionEnabled => _isReducedMotion;

    public double CurrentTimeSeconds { get; private set; }

    public void SetReducedMotion(bool isReducedMotion)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetReducedMotion(isReducedMotion));
            return;
        }

        _isReducedMotion = isReducedMotion;
        OnReducedMotionUpdated(isReducedMotion);

        if (isReducedMotion)
        {
            _loopTimer.Stop();
            SeekToTime(HeroKeyframeSeconds);
            return;
        }

        SyncLoopTimerState();
    }

    public void StartLiveLoop()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(StartLiveLoop);
            return;
        }

        _wantsLiveLoop = true;
        _loopStartTimestamp = Stopwatch.GetTimestamp();

        if (_isReducedMotion)
        {
            _loopTimer.Stop();
            SeekToTime(HeroKeyframeSeconds);
            return;
        }

        SeekToTime(0.0);
        SyncLoopTimerState();
    }

    public void StopLiveLoop()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(StopLiveLoop);
            return;
        }

        _wantsLiveLoop = false;
        _loopTimer.Stop();
    }

    public void SeekToTime(double seconds)
    {
        var duration = Math.Max(0.1, DurationSeconds);
        var safeSeconds = double.IsFinite(seconds) ? seconds : 0.0;
        var normalized = safeSeconds % duration;
        if (normalized < 0.0)
        {
            normalized += duration;
        }

        CurrentTimeSeconds = normalized;
        RenderAtTime(normalized);
    }

    protected abstract void RenderAtTime(double seconds);

    protected virtual void OnReducedMotionUpdated(bool isReducedMotion)
    {
    }

    protected void EnsureThemeTokensLoaded()
    {
        if (TryFindResource("SurfaceSettingsCard") is not null)
        {
            return;
        }

        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = ThemeTokensUri });
    }

    protected DropShadowEffect CreateAuroraOuterGlowEffect(double opacityMultiplier = 1.0)
    {
        var glowColor = TryFindResource("AuroraAmbientGlowColor") is Color tokenColor
            ? tokenColor
            : Colors.Transparent;
        var blurRadius = TryFindResource("AuroraAmbientGlowBlurRadius") is double blur && double.IsFinite(blur)
            ? blur
            : 10.0;
        var baseOpacity = TryFindResource("AuroraAmbientGlowOpacity") is double op && double.IsFinite(op)
            ? op
            : 0.72;

        return new DropShadowEffect
        {
            Color = glowColor,
            ShadowDepth = 0,
            BlurRadius = blurRadius,
            Opacity = Math.Clamp(baseOpacity * opacityMultiplier, 0.0, 1.0)
        };
    }

    protected DropShadowEffect CreateElevationShadowEffect(double opacity = 0.48, double blur = 18.0, double depth = 6.0)
    {
        var shadowColor = TryFindResource("DropShadowColor") is Color tokenColor
            ? tokenColor
            : Colors.Black;

        return new DropShadowEffect
        {
            Color = shadowColor,
            Direction = 270,
            ShadowDepth = depth,
            BlurRadius = blur,
            Opacity = Math.Clamp(opacity, 0.0, 1.0)
        };
    }

    protected static LinearGradientBrush CreateRotatedAuroraBrush(FrameworkElement resourceOwner, double angleDegrees)
    {
        var teal = resourceOwner.TryFindResource("AuroraGlowTealColor") is Color c0 ? c0 : Colors.Transparent;
        var cyan = resourceOwner.TryFindResource("AuroraGlowCyanColor") is Color c1 ? c1 : Colors.Transparent;
        var blue = resourceOwner.TryFindResource("AuroraGlowBlueColor") is Color c2 ? c2 : Colors.Transparent;
        var magenta = resourceOwner.TryFindResource("AuroraGlowMagentaColor") is Color c3 ? c3 : Colors.Transparent;
        var amber = resourceOwner.TryFindResource("AuroraGlowAmberColor") is Color c4 ? c4 : Colors.Transparent;

        return new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            RelativeTransform = new RotateTransform(angleDegrees, 0.5, 0.5),
            GradientStops =
            [
                new GradientStop(teal, 0.0),
                new GradientStop(cyan, 0.25),
                new GradientStop(blue, 0.50),
                new GradientStop(magenta, 0.75),
                new GradientStop(amber, 1.0)
            ]
        };
    }

    protected static double Clamp01(double value) => Math.Clamp(value, 0.0, 1.0);

    protected static double SegmentProgress(double t, double start, double end) =>
        end <= start ? 1.0 : Clamp01((t - start) / (end - start));

    protected static double EaseOutCubic(double x)
    {
        var u = 1.0 - Clamp01(x);
        return 1.0 - (u * u * u);
    }

    protected static double EaseInOutCubic(double x)
    {
        var t = Clamp01(x);
        return t < 0.5
            ? 4.0 * t * t * t
            : 1.0 - (Math.Pow((-2.0 * t) + 2.0, 3.0) / 2.0);
    }

    protected static double Lerp(double a, double b, double t) =>
        a + ((b - a) * Clamp01(t));

    private void OnLoopTimerTick(object? sender, EventArgs e)
    {
        if (!_wantsLiveLoop || _isReducedMotion)
        {
            _loopTimer.Stop();
            return;
        }

        var elapsedSeconds = Stopwatch.GetElapsedTime(_loopStartTimestamp).TotalSeconds;
        SeekToTime(elapsedSeconds);
    }

    private void SyncLoopTimerState()
    {
        if (!_wantsLiveLoop || _isReducedMotion || (IsLoaded && !IsVisible))
        {
            _loopTimer.Stop();
            return;
        }

        if (!_loopTimer.IsEnabled)
        {
            _loopStartTimestamp = Stopwatch.GetTimestamp() - TimeSpan.FromSeconds(CurrentTimeSeconds).Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond;
            _loopTimer.Start();
        }
    }
}
