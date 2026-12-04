using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Shima.Widgets.NowPlaying.Views;

/// <summary>
/// 5-bar animated audio waveform indicator driven by independent ScaleTransform.ScaleY animations.
/// Preserves inherited DataContext so parent IsPlaying / IsReducedMotionEnabled bindings resolve cleanly.
/// </summary>
public partial class AudioWaveformVisualizer : UserControl
{
    private const double PausedScaleY = 0.25;

    private static readonly (double Min, double Max, int DurationMs, int DelayMs, double StaticReduced)[] BarSpecs =
    [
        (0.22, 0.88, 440, 0, 0.48),
        (0.24, 1.00, 380, 60, 0.82),
        (0.22, 0.94, 520, 110, 0.62),
        (0.25, 1.00, 410, 160, 0.94),
        (0.22, 0.82, 600, 210, 0.50)
    ];

    public static readonly DependencyProperty IsPlayingProperty =
        DependencyProperty.Register(
            nameof(IsPlaying),
            typeof(bool),
            typeof(AudioWaveformVisualizer),
            new PropertyMetadata(false, OnAnimationInputChanged));

    public static readonly DependencyProperty IsReducedMotionEnabledProperty =
        DependencyProperty.Register(
            nameof(IsReducedMotionEnabled),
            typeof(bool),
            typeof(AudioWaveformVisualizer),
            new PropertyMetadata(false, OnAnimationInputChanged));

    public static readonly DependencyProperty IsAuroraGlowActiveProperty =
        DependencyProperty.Register(
            nameof(IsAuroraGlowActive),
            typeof(bool),
            typeof(AudioWaveformVisualizer),
            new PropertyMetadata(false, OnAuroraStyleChanged));

    private readonly Border[] _bars;
    private readonly ScaleTransform[] _barScales;
    private DropShadowEffect? _auroraGlowEffect;
    private bool _isAnimating;

    public AudioWaveformVisualizer()
    {
        InitializeComponent();
        _bars = [Bar0, Bar1, Bar2, Bar3, Bar4];
        _barScales = [BarScale0, BarScale1, BarScale2, BarScale3, BarScale4];

        Loaded += (_, _) =>
        {
            _auroraGlowEffect = null;
            UpdateAuroraStyle();
            UpdateAnimationState();
        };
        Unloaded += (_, _) => StopAnimations(settleToPaused: !IsPlaying);
        IsVisibleChanged += (_, _) => UpdateAnimationState();
    }

    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    public bool IsReducedMotionEnabled
    {
        get => (bool)GetValue(IsReducedMotionEnabledProperty);
        set => SetValue(IsReducedMotionEnabledProperty, value);
    }

    public bool IsAuroraGlowActive
    {
        get => (bool)GetValue(IsAuroraGlowActiveProperty);
        set => SetValue(IsAuroraGlowActiveProperty, value);
    }

    public bool IsAnimating => _isAnimating;

    private static void OnAnimationInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AudioWaveformVisualizer visualizer)
        {
            visualizer.UpdateAnimationState();
        }
    }

    private static void OnAuroraStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AudioWaveformVisualizer visualizer)
        {
            visualizer.UpdateAuroraStyle();
        }
    }

    private void UpdateAuroraStyle()
    {
        var barBrushKey = IsAuroraGlowActive ? "WaveformAuroraBrush" : "AccentBrush";
        foreach (var bar in _bars)
        {
            bar.SetResourceReference(Border.BackgroundProperty, barBrushKey);
        }

        if (IsAuroraGlowActive)
        {
            _auroraGlowEffect ??= CreateAuroraGlowEffect();
            if (!ReferenceEquals(BarsPanel.Effect, _auroraGlowEffect))
            {
                BarsPanel.Effect = _auroraGlowEffect;
            }
        }
        else if (BarsPanel.Effect is not null)
        {
            BarsPanel.Effect = null;
        }
    }

    private DropShadowEffect CreateAuroraGlowEffect()
    {
        var glowColor = TryFindResource("AuroraAmbientGlowColor") is Color tokenColor
            ? tokenColor
            : Colors.Cyan;
        var blurRadius = TryFindResource("WaveformAuroraGlowBlurRadius") is double blur && double.IsFinite(blur)
            ? blur
            : 5.0;
        var opacity = TryFindResource("WaveformAuroraGlowOpacity") is double op && double.IsFinite(op)
            ? op
            : 0.55;

        return new DropShadowEffect
        {
            Color = glowColor,
            ShadowDepth = 0,
            BlurRadius = blurRadius,
            Opacity = Math.Clamp(opacity, 0.0, 1.0)
        };
    }

    public void UpdateAnimationState()
    {
        BarsPanel.Opacity = IsPlaying ? 1.0 : 0.45;

        if (IsPlaying && IsVisible && IsLoaded && !IsReducedMotionEnabled)
        {
            StartAnimations();
            return;
        }

        StopAnimations(settleToPaused: !IsPlaying);
    }

    private void StartAnimations()
    {
        if (_isAnimating)
        {
            return;
        }

        _isAnimating = true;
        for (var i = 0; i < _barScales.Length; i++)
        {
            var spec = BarSpecs[i];
            var anim = new DoubleAnimation
            {
                From = spec.Min,
                To = spec.Max,
                Duration = TimeSpan.FromMilliseconds(spec.DurationMs),
                BeginTime = TimeSpan.FromMilliseconds(spec.DelayMs),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            _barScales[i].BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }
    }

    private void StopAnimations(bool settleToPaused)
    {
        _isAnimating = false;
        for (var i = 0; i < _barScales.Length; i++)
        {
            _barScales[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _barScales[i].ScaleY = settleToPaused
                ? PausedScaleY
                : IsPlaying && IsReducedMotionEnabled
                    ? BarSpecs[i].StaticReduced
                    : PausedScaleY;
        }
    }

    /// <summary>
    /// Evaluates the exact deterministic 5-bar waveform heights at <paramref name="timeSeconds"/>
    /// for live showcase loops and jitter-free off-screen frame capture.
    /// </summary>
    public void ApplyDeterministicSampleTime(double timeSeconds)
    {
        UpdateAuroraStyle();
        _isAnimating = false;

        for (var i = 0; i < _barScales.Length; i++)
        {
            _barScales[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }

        if (!IsPlaying)
        {
            BarsPanel.Opacity = 0.45;
            for (var i = 0; i < _barScales.Length; i++)
            {
                _barScales[i].ScaleY = PausedScaleY;
            }

            return;
        }

        BarsPanel.Opacity = 1.0;
        if (IsReducedMotionEnabled)
        {
            for (var i = 0; i < _barScales.Length; i++)
            {
                _barScales[i].ScaleY = BarSpecs[i].StaticReduced;
            }

            return;
        }

        var tMs = Math.Max(0.0, double.IsFinite(timeSeconds) ? timeSeconds * 1000.0 : 0.0);
        for (var i = 0; i < _barScales.Length; i++)
        {
            var spec = BarSpecs[i];
            var localMs = tMs - spec.DelayMs;
            if (localMs <= 0.0)
            {
                _barScales[i].ScaleY = spec.Min;
                continue;
            }

            var cycleMs = spec.DurationMs * 2.0;
            var phaseMs = localMs % cycleMs;
            var normalized = phaseMs <= spec.DurationMs
                ? phaseMs / spec.DurationMs
                : 2.0 - (phaseMs / spec.DurationMs);
            var eased = 0.5 - (0.5 * Math.Cos(Math.PI * Math.Clamp(normalized, 0.0, 1.0)));
            _barScales[i].ScaleY = spec.Min + ((spec.Max - spec.Min) * eased);
        }
    }
}
