using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Shima.Core.Contracts;

namespace Shima.Widgets.NowPlaying.Views;

public partial class NowPlayingView : UserControl, IReducedMotionAware, IIslandBorderStyleAware
{
    public static readonly DependencyProperty IsAuroraGlowActiveProperty =
        DependencyProperty.Register(
            nameof(IsAuroraGlowActive),
            typeof(bool),
            typeof(NowPlayingView),
            new PropertyMetadata(false, OnAuroraGlowActiveChanged));

    private readonly NowPlayingWidgetViewModel _viewModel;
    private DropShadowEffect? _seekBarGlowEffect;

    public NowPlayingView(NowPlayingWidgetViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = _viewModel;
        Loaded += (_, _) =>
        {
            _seekBarGlowEffect = null;
            UpdateSeekBarAuroraEffect();
        };
        SeekSlider.Loaded += (_, _) => UpdateSeekBarAuroraEffect();
        SeekSlider.IsVisibleChanged += (_, _) =>
        {
            if (SeekSlider.IsVisible)
            {
                UpdateSeekBarAuroraEffect();
            }
        };
        _viewModel.AttachUiDispatcher(action =>
        {
            if (Dispatcher.CheckAccess())
            {
                action();
            }
            else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                _ = Dispatcher.BeginInvoke(action);
            }
        });
    }

    public bool IsAuroraGlowActive
    {
        get => (bool)GetValue(IsAuroraGlowActiveProperty);
        set => SetValue(IsAuroraGlowActiveProperty, value);
    }

    public void SetReducedMotion(bool isReducedMotion)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(() => SetReducedMotion(isReducedMotion));
            }

            return;
        }

        ExpandedWaveformVisualizer.IsReducedMotionEnabled = isReducedMotion;
    }

    public void SetIslandBorderStyle(IslandBorderStyle borderStyle)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(() => SetIslandBorderStyle(borderStyle));
            }

            return;
        }

        var auroraActive = borderStyle == IslandBorderStyle.AuroraGlow;
        IsAuroraGlowActive = auroraActive;
        ExpandedWaveformVisualizer.IsAuroraGlowActive = auroraActive;
    }

    private static void OnAuroraGlowActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is NowPlayingView view)
        {
            view.UpdateSeekBarAuroraEffect();
        }
    }

    private void UpdateSeekBarAuroraEffect()
    {
        SeekSlider.ApplyTemplate();
        if (SeekSlider.Template?.FindName("PART_Track", SeekSlider) is not Track track)
        {
            return;
        }

        if (track.DecreaseRepeatButton is not null)
        {
            track.DecreaseRepeatButton.ApplyTemplate();
            if (track.DecreaseRepeatButton.Template?.FindName("SeekFillBorder", track.DecreaseRepeatButton) is Border fillBorder)
            {
                fillBorder.SetResourceReference(
                    Border.BackgroundProperty,
                    IsAuroraGlowActive ? "SeekBarAuroraBrush" : "AccentBrush");
                fillBorder.Effect = IsAuroraGlowActive
                    ? (_seekBarGlowEffect ??= CreateSeekBarGlowEffect())
                    : null;
            }
        }

        if (track.Thumb is not null)
        {
            track.Thumb.ApplyTemplate();
            if (track.Thumb.Template?.FindName("SeekThumbEllipse", track.Thumb) is System.Windows.Shapes.Ellipse thumbEllipse)
            {
                thumbEllipse.SetResourceReference(
                    System.Windows.Shapes.Shape.StrokeProperty,
                    IsAuroraGlowActive ? "BorderAuroraGlow" : "AccentBrush");
            }
        }
    }

    private DropShadowEffect CreateSeekBarGlowEffect()
    {
        var glowColor = TryFindResource("AuroraAmbientGlowColor") is Color tokenColor
            ? tokenColor
            : Colors.Cyan;
        var blurRadius = TryFindResource("SeekBarAuroraGlowBlurRadius") is double r && double.IsFinite(r)
            ? r
            : 6.0;
        var opacity = TryFindResource("SeekBarAuroraGlowOpacity") is double o && double.IsFinite(o)
            ? Math.Clamp(o, 0.0, 1.0)
            : 0.55;

        return new DropShadowEffect
        {
            Color = glowColor,
            BlurRadius = blurRadius,
            ShadowDepth = 0,
            Opacity = opacity
        };
    }

    private async void OnPreviousClicked(object sender, RoutedEventArgs e) =>
        await _viewModel.PreviousTrackAsync().ConfigureAwait(true);

    private async void OnPlayPauseClicked(object sender, RoutedEventArgs e) =>
        await _viewModel.TogglePlayPauseAsync().ConfigureAwait(true);

    private async void OnNextClicked(object sender, RoutedEventArgs e) =>
        await _viewModel.NextTrackAsync().ConfigureAwait(true);

    private void OnSettingsClicked(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _viewModel.OpenSettings();
    }

    private void OnSeekPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.CanSeek)
        {
            _viewModel.BeginScrub();
        }
    }

    private async void OnSeekPreviewMouseUp(object sender, MouseButtonEventArgs e) =>
        await CommitCurrentSeekAsync().ConfigureAwait(true);

    private async void OnSeekLostMouseCapture(object sender, MouseEventArgs e) =>
        await CommitCurrentSeekAsync().ConfigureAwait(true);

    private async void OnSeekValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || !_viewModel.CanSeek)
        {
            return;
        }

        if (_viewModel.IsUserScrubbing)
        {
            _viewModel.PreviewScrubSeconds(e.NewValue);
            return;
        }

        if (SeekSlider.IsKeyboardFocusWithin && Math.Abs(e.NewValue - _viewModel.ProgressSeconds) >= 0.5)
        {
            await _viewModel.CommitScrubAsync(e.NewValue).ConfigureAwait(true);
        }
    }

    private async Task CommitCurrentSeekAsync()
    {
        if (_viewModel.IsUserScrubbing)
        {
            await _viewModel.CommitScrubAsync(SeekSlider.Value).ConfigureAwait(true);
        }
    }
}
