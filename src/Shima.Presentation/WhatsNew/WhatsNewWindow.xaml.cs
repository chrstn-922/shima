using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Shima.Core.Contracts;
using Shima.Presentation.Theming;
using Shima.Presentation.WhatsNew.Demos;

namespace Shima.Presentation.WhatsNew;

/// <summary>
/// Paginated "What's new with Shima?" showcase window hosting 6 deterministic live WPF mini-demos
/// styled strictly from ThemeTokens.xaml with Reduced Motion awareness and zero-CPU teardown on close.
/// </summary>
public partial class WhatsNewWindow : Window, IReducedMotionAware
{
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    internal const double ActiveIndicatorWidthDip = 24.0;
    internal const double InactiveIndicatorWidthDip = 8.0;
    private const double InactiveIndicatorRestingOpacity = 0.78;
    private const double IndicatorMorphDurationMs = 220.0;
    private const double IndicatorHoverDurationMs = 140.0;
    private const double CopyTransitionDurationMs = 180.0;
    private const double WindowOpenDurationMs = 150.0;

    private readonly IReadOnlyList<WhatsNewSlideDescriptor> _slides;
    private readonly IWhatsNewDemoScene?[] _sceneCache;
    private readonly Border[] _dotElements;
    private readonly IPowerAndMotionMonitor? _powerMonitor;
    private readonly CubicEase _cubicEaseOut = new() { EasingMode = EasingMode.EaseOut };
    private readonly QuadraticEase _quadraticEaseOut = new() { EasingMode = EasingMode.EaseOut };

    private int _currentSlideIndex = -1;
    private int _hoveredDotIndex = -1;
    private bool _isReducedMotion;
    private bool _isClosed;

    public WhatsNewWindow(
        IPowerAndMotionMonitor? powerMonitor = null,
        ThemeRenderer? themeRenderer = null,
        string versionLabel = "v1.1.0")
    {
        _powerMonitor = powerMonitor;
        _slides = WhatsNewSlideCatalog.CreateDefaultSlides();
        _sceneCache = new IWhatsNewDemoScene?[_slides.Count];
        _cubicEaseOut.Freeze();
        _quadraticEaseOut.Freeze();

        InitializeComponent();
        BrandIconLoader.AttachWindowIcons(this);
        themeRenderer?.AttachFrameworkElement(this);

        if (!string.IsNullOrWhiteSpace(versionLabel))
        {
            VersionBadgeText.Text = versionLabel.StartsWith('v') || versionLabel.StartsWith('V')
                ? versionLabel
                : $"v{versionLabel}";
        }

        _dotElements = new Border[_slides.Count];
        for (var i = 0; i < _slides.Count; i++)
        {
            var slideIndex = i;
            var dot = new Border
            {
                Width = InactiveIndicatorWidthDip,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, i == _slides.Count - 1 ? 0 : 7, 0),
                Opacity = InactiveIndicatorRestingOpacity,
                ToolTip = _slides[i].Title,
                Cursor = Cursors.Hand
            };
            AutomationProperties.SetName(dot, $"Slide {i + 1}: {_slides[i].Title}");
            AutomationProperties.SetAutomationId(dot, $"WhatsNewStepDot{i}");

            dot.MouseEnter += (_, _) =>
            {
                if (_isClosed)
                {
                    return;
                }

                _hoveredDotIndex = slideIndex;
                UpdateInactiveDotHover(slideIndex, hovered: true);
            };
            dot.MouseLeave += (_, _) =>
            {
                if (_hoveredDotIndex == slideIndex)
                {
                    _hoveredDotIndex = -1;
                }

                if (!_isClosed)
                {
                    UpdateInactiveDotHover(slideIndex, hovered: false);
                }
            };
            dot.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                SelectSlide(slideIndex);
            };
            _dotElements[i] = dot;
            ProgressDotsPanel.Children.Add(dot);
        }

        if (_powerMonitor is not null)
        {
            _isReducedMotion = _powerMonitor.IsReducedMotionEnabled;
            _powerMonitor.ReducedMotionChanged += OnPowerMonitorReducedMotionChanged;
        }

        PreviewKeyDown += OnWindowPreviewKeyDown;
        Loaded += OnWindowLoaded;
        Closed += OnWindowClosed;

        SelectSlide(0);
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        WhatsNewRootContainer.BeginAnimation(OpacityProperty, null);
        WhatsNewOpenScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        WhatsNewOpenScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        if (_isReducedMotion)
        {
            WhatsNewRootContainer.Opacity = 1.0;
            WhatsNewOpenScaleTransform.ScaleX = 1.0;
            WhatsNewOpenScaleTransform.ScaleY = 1.0;
            return;
        }

        var duration = TimeSpan.FromMilliseconds(WindowOpenDurationMs);
        WhatsNewRootContainer.Opacity = 0.0;
        WhatsNewOpenScaleTransform.ScaleX = 0.96;
        WhatsNewOpenScaleTransform.ScaleY = 0.96;

        var fade = new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = _cubicEaseOut };
        var scaleX = new DoubleAnimation(0.96, 1.0, duration) { EasingFunction = _cubicEaseOut };
        var scaleY = new DoubleAnimation(0.96, 1.0, duration) { EasingFunction = _cubicEaseOut };
        fade.Completed += (_, _) =>
        {
            if (_isClosed)
            {
                return;
            }

            WhatsNewRootContainer.BeginAnimation(OpacityProperty, null);
            WhatsNewOpenScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            WhatsNewOpenScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            WhatsNewRootContainer.Opacity = 1.0;
            WhatsNewOpenScaleTransform.ScaleX = 1.0;
            WhatsNewOpenScaleTransform.ScaleY = 1.0;
        };

        WhatsNewRootContainer.BeginAnimation(OpacityProperty, fade);
        WhatsNewOpenScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
        WhatsNewOpenScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
    }

    public int CurrentSlideIndex => _currentSlideIndex;

    public int SlideCount => _slides.Count;

    public IReadOnlyList<WhatsNewSlideDescriptor> Slides => _slides;

    public IWhatsNewDemoScene? ActiveScene =>
        _currentSlideIndex >= 0 && _currentSlideIndex < _sceneCache.Length
            ? _sceneCache[_currentSlideIndex]
            : null;

    public void SetReducedMotion(bool isReducedMotion)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetReducedMotion(isReducedMotion));
            return;
        }

        _isReducedMotion = isReducedMotion;
        if (isReducedMotion)
        {
            SnapIndicatorsAndCopyImmediate();
        }

        foreach (var cached in _sceneCache)
        {
            cached?.SetReducedMotion(isReducedMotion);
        }

        if (!_isClosed && ActiveScene is { } active && !isReducedMotion)
        {
            active.StartLiveLoop();
        }
    }

    public void SelectSlide(int index)
    {
        if (_slides.Count == 0)
        {
            return;
        }

        var clamped = Math.Clamp(index, 0, _slides.Count - 1);
        var previousIndex = _currentSlideIndex;

        // Stop all previously active scenes immediately before switching
        for (var i = 0; i < _sceneCache.Length; i++)
        {
            if (i != clamped)
            {
                _sceneCache[i]?.StopLiveLoop();
            }
        }

        _currentSlideIndex = clamped;
        var descriptor = _slides[clamped];

        var scene = _sceneCache[clamped];
        if (scene is null)
        {
            scene = descriptor.CreateScene();
            _sceneCache[clamped] = scene;
        }

        scene.SetReducedMotion(_isReducedMotion);
        DemoScenePresenter.Content = scene;
        SlideHeadlineText.Text = descriptor.Title;
        SlideBodyText.Text = descriptor.Description;

        BackButton.IsEnabled = clamped > 0;
        var isLastSlide = clamped == _slides.Count - 1;
        NextOrDoneButton.Content = isLastSlide ? "Got it" : "Next";

        var animate = IsLoaded && !_isReducedMotion && !_isClosed && previousIndex >= 0 && previousIndex != clamped;
        UpdateIndicators(clamped, animate);
        UpdateSlideCopyTransition(movingForward: clamped >= previousIndex, animate);

        if (!_isClosed)
        {
            scene.StartLiveLoop();
        }
    }

    private void UpdateIndicators(int activeIndex, bool animate)
    {
        for (var i = 0; i < _dotElements.Length; i++)
        {
            var dot = _dotElements[i];
            var isCurrent = i == activeIndex;
            var isHovered = !isCurrent && _hoveredDotIndex == i;

            var targetWidth = isCurrent ? ActiveIndicatorWidthDip : InactiveIndicatorWidthDip;
            var targetOpacity = isCurrent || isHovered ? 1.0 : InactiveIndicatorRestingOpacity;
            var brushKey = isCurrent
                ? "SettingsPrimaryButton"
                : isHovered
                    ? "SurfacePillButtonHover"
                    : "DotInactiveBrush";

            dot.SetResourceReference(Border.BackgroundProperty, brushKey);

            var currentWidth = double.IsNaN(dot.Width) ? InactiveIndicatorWidthDip : dot.Width;
            dot.BeginAnimation(FrameworkElement.WidthProperty, null);
            dot.BeginAnimation(UIElement.OpacityProperty, null);

            if (animate)
            {
                dot.Width = currentWidth;
                dot.BeginAnimation(
                    FrameworkElement.WidthProperty,
                    new DoubleAnimation(currentWidth, targetWidth, TimeSpan.FromMilliseconds(IndicatorMorphDurationMs))
                    {
                        EasingFunction = _cubicEaseOut
                    });
                dot.BeginAnimation(
                    UIElement.OpacityProperty,
                    new DoubleAnimation(dot.Opacity, targetOpacity, TimeSpan.FromMilliseconds(IndicatorMorphDurationMs))
                    {
                        EasingFunction = _cubicEaseOut
                    });
            }
            else
            {
                dot.Width = targetWidth;
                dot.Opacity = targetOpacity;
            }
        }
    }

    private void UpdateInactiveDotHover(int index, bool hovered)
    {
        if (index < 0 || index >= _dotElements.Length || index == _currentSlideIndex)
        {
            return;
        }

        var dot = _dotElements[index];
        var targetOpacity = hovered ? 1.0 : InactiveIndicatorRestingOpacity;
        dot.SetResourceReference(Border.BackgroundProperty, hovered ? "SurfacePillButtonHover" : "DotInactiveBrush");

        dot.BeginAnimation(UIElement.OpacityProperty, null);
        if (IsLoaded && !_isReducedMotion)
        {
            dot.BeginAnimation(
                UIElement.OpacityProperty,
                new DoubleAnimation(dot.Opacity, targetOpacity, TimeSpan.FromMilliseconds(IndicatorHoverDurationMs))
                {
                    EasingFunction = _quadraticEaseOut
                });
        }
        else
        {
            dot.Opacity = targetOpacity;
        }
    }

    private void UpdateSlideCopyTransition(bool movingForward, bool animate)
    {
        SlideCopyPanel.BeginAnimation(UIElement.OpacityProperty, null);
        SlideCopyTranslateTransform.BeginAnimation(TranslateTransform.YProperty, null);

        if (!animate)
        {
            SlideCopyPanel.Opacity = 1.0;
            SlideCopyTranslateTransform.Y = 0.0;
            return;
        }

        SlideCopyPanel.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(CopyTransitionDurationMs))
            {
                EasingFunction = _cubicEaseOut
            });
        var fromY = movingForward ? 6.0 : -6.0;
        SlideCopyTranslateTransform.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(fromY, 0.0, TimeSpan.FromMilliseconds(CopyTransitionDurationMs))
            {
                EasingFunction = _cubicEaseOut
            });
    }

    private void SnapIndicatorsAndCopyImmediate()
    {
        WhatsNewRootContainer.BeginAnimation(OpacityProperty, null);
        WhatsNewOpenScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        WhatsNewOpenScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        WhatsNewRootContainer.Opacity = 1.0;
        WhatsNewOpenScaleTransform.ScaleX = 1.0;
        WhatsNewOpenScaleTransform.ScaleY = 1.0;

        var active = Math.Clamp(_currentSlideIndex, 0, _slides.Count - 1);
        UpdateIndicators(active, animate: false);
        UpdateSlideCopyTransition(movingForward: true, animate: false);
    }

    private void CancelAllUiAnimations()
    {
        foreach (var dot in _dotElements)
        {
            dot.BeginAnimation(FrameworkElement.WidthProperty, null);
            dot.BeginAnimation(UIElement.OpacityProperty, null);
        }

        SlideCopyPanel.BeginAnimation(UIElement.OpacityProperty, null);
        SlideCopyTranslateTransform.BeginAnimation(TranslateTransform.YProperty, null);
        WhatsNewRootContainer.BeginAnimation(OpacityProperty, null);
        WhatsNewOpenScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        WhatsNewOpenScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        WhatsNewRootContainer.Opacity = 1.0;
        WhatsNewOpenScaleTransform.ScaleX = 1.0;
        WhatsNewOpenScaleTransform.ScaleY = 1.0;
    }

    public void GoNext()
    {
        if (_currentSlideIndex < _slides.Count - 1)
        {
            SelectSlide(_currentSlideIndex + 1);
            return;
        }

        Close();
    }

    public void GoBack()
    {
        if (_currentSlideIndex > 0)
        {
            SelectSlide(_currentSlideIndex - 1);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyDarkWindowChrome();
    }

    private void ApplyDarkWindowChrome()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == 0)
            {
                return;
            }

            var dark = 1;
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
            {
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref dark, sizeof(int));
            }

            var round = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
        }
        catch
        {
            // Ignore DWM attribute fallbacks on older Windows builds.
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    private void OnPowerMonitorReducedMotionChanged(object? sender, bool isReducedMotion) =>
        SetReducedMotion(isReducedMotion);

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
                // Ignore DragMove if mouse button released immediately.
            }
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Right && _currentSlideIndex < _slides.Count - 1)
        {
            e.Handled = true;
            GoNext();
        }
        else if (e.Key == Key.Left && _currentSlideIndex > 0)
        {
            e.Handled = true;
            GoBack();
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) => GoBack();

    private void OnNextOrDoneClicked(object sender, RoutedEventArgs e) => GoNext();

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        CancelAllUiAnimations();
        PreviewKeyDown -= OnWindowPreviewKeyDown;
        Closed -= OnWindowClosed;

        if (_powerMonitor is not null)
        {
            _powerMonitor.ReducedMotionChanged -= OnPowerMonitorReducedMotionChanged;
        }

        foreach (var cached in _sceneCache)
        {
            cached?.StopLiveLoop();
        }
    }
}
