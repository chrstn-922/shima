using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Shima.Core.Contracts;

namespace Shima.Widgets.Developer.Views;

public partial class DeveloperCompactCompanionView : UserControl, IReducedMotionAware
{
    private const double MinSweepSegmentWidth = 44.0;
    private const double MaxSweepSegmentWidth = 72.0;

    private readonly DeveloperWidgetViewModel _viewModel;
    private bool _isReducedMotion;
    private bool _isWorkingAnimationActive;
    private double _lastSweepSpanWidth;
    private double _currentSegmentWidth = 64.0;

    public DeveloperCompactCompanionView(DeveloperWidgetViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        _viewModel.AttachUiDispatcher(DispatchToUi);
        DataContext = _viewModel;

        Loaded += (_, _) => UpdateSweepAnimation();
        Unloaded += (_, _) => StopSweepAnimation(immediate: true);
        IsVisibleChanged += (_, _) => UpdateSweepAnimation();
        CompanionTrackRoot.SizeChanged += (_, _) =>
        {
            if (_isWorkingAnimationActive && Math.Abs(CompanionTrackRoot.ActualWidth - _lastSweepSpanWidth) > 2.0)
            {
                RestartSweepAnimation();
            }
        };
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    public bool IsWorkingSweepActive => _isWorkingAnimationActive;

    public void SetReducedMotion(bool isReducedMotion)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetReducedMotion(isReducedMotion));
            return;
        }

        if (_isReducedMotion == isReducedMotion)
        {
            return;
        }

        _isReducedMotion = isReducedMotion;
        UpdateSweepAnimation();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(DeveloperWidgetViewModel.BarVisualState))
        {
            UpdateSweepAnimation();
        }
    }

    private void UpdateSweepAnimation()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(UpdateSweepAnimation);
            return;
        }

        var shouldAnimateWorking = IsVisible
            && !_isReducedMotion
            && _viewModel.BarVisualState == DeveloperBarVisualState.Working;

        if (shouldAnimateWorking)
        {
            StartSweepAnimation();
        }
        else
        {
            StopSweepAnimation(immediate: _isReducedMotion || !IsVisible);
        }
    }

    private void RestartSweepAnimation()
    {
        StopSweepAnimation(immediate: true);
        UpdateSweepAnimation();
    }

    private void StartSweepAnimation()
    {
        if (_isWorkingAnimationActive)
        {
            return;
        }

        _isWorkingAnimationActive = true;
        var trackWidth = CompanionTrackRoot.ActualWidth > 16.0 ? CompanionTrackRoot.ActualWidth : 208.0;
        _lastSweepSpanWidth = trackWidth;
        _currentSegmentWidth = Math.Clamp(trackWidth * 0.32, MinSweepSegmentWidth, MaxSweepSegmentWidth);

        // Hold the underlying ProgressBar at 0% so only the traveling green bar animates across the track.
        CompanionProgressBar.BeginAnimation(ProgressBar.ValueProperty, new DoubleAnimation(0.0, 0.0, TimeSpan.Zero));
        CompanionProgressBar.BeginAnimation(OpacityProperty, null);
        CompanionProgressBar.Opacity = 1.0;

        CompanionSweepHighlight.Width = _currentSegmentWidth;
        CompanionSweepHighlight.BeginAnimation(OpacityProperty, null);
        CompanionSweepHighlight.Opacity = 1.0;

        var sweepAnim = new DoubleAnimation(-_currentSegmentWidth, trackWidth, TimeSpan.FromMilliseconds(1250))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            RepeatBehavior = RepeatBehavior.Forever
        };
        CompanionSweepTransform.BeginAnimation(TranslateTransform.XProperty, sweepAnim);
    }

    private void StopSweepAnimation(bool immediate)
    {
        var wasWorkingAnimationActive = _isWorkingAnimationActive;
        _isWorkingAnimationActive = false;

        if (immediate || !wasWorkingAnimationActive || _viewModel.BarVisualState is DeveloperBarVisualState.Attention or DeveloperBarVisualState.ErrorFailed)
        {
            CompanionSweepTransform.BeginAnimation(TranslateTransform.XProperty, null);
            CompanionSweepTransform.X = -_currentSegmentWidth;

            CompanionSweepHighlight.BeginAnimation(OpacityProperty, null);
            CompanionSweepHighlight.Opacity = 0.0;

            // Restore the bound static BarFillPercent (55% under Reduced Motion while Working, 100% for Attention/ErrorFailed, 0% for Idle).
            CompanionProgressBar.BeginAnimation(ProgressBar.ValueProperty, null);
            CompanionProgressBar.BeginAnimation(OpacityProperty, null);
            CompanionProgressBar.Opacity = 1.0;
            return;
        }

        // Transitioning out of Working to Finished/Idle: complete the bar to 100% and fade the traveling segment out.
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var completeBarAnim = new DoubleAnimation(CompanionProgressBar.Value, 100.0, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = easing
        };
        CompanionProgressBar.BeginAnimation(ProgressBar.ValueProperty, completeBarAnim);

        var settleFade = new DoubleAnimation(CompanionSweepHighlight.Opacity, 0.0, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = easing
        };
        settleFade.Completed += (_, _) =>
        {
            if (!_isWorkingAnimationActive)
            {
                CompanionSweepTransform.BeginAnimation(TranslateTransform.XProperty, null);
                CompanionSweepTransform.X = -_currentSegmentWidth;
                CompanionSweepHighlight.BeginAnimation(OpacityProperty, null);
                CompanionSweepHighlight.Opacity = 0.0;
            }
        };
        CompanionSweepHighlight.BeginAnimation(OpacityProperty, settleFade);
    }

    private void DispatchToUi(Action action)
    {
        if (Dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.BeginInvoke(action);
        }
    }
}
