using System.Windows;
using System.Windows.Controls;

namespace Shima.Presentation.WhatsNew.Demos;

public partial class DevProgressBarDemo : WhatsNewDemoSceneBase
{
    private const double TrackFullWidth = 280.0;

    public DevProgressBarDemo()
    {
        InitializeComponent();
        IslandGlowHalo.Effect = CreateAuroraOuterGlowEffect(0.75);
        SeekToTime(HeroKeyframeSeconds);
    }

    public override string Slug => "06-dev-progress-bar";

    public override double DurationSeconds => 6.0;

    public override double HeroKeyframeSeconds => 3.3;

    protected override void OnReducedMotionUpdated(bool isReducedMotion)
    {
        CompanionWaveform.IsReducedMotionEnabled = isReducedMotion;
    }

    protected override void RenderAtTime(double seconds)
    {
        CompanionWaveform.IsReducedMotionEnabled = IsReducedMotionEnabled;
        CompanionWaveform.ApplyDeterministicSampleTime(seconds);

        // 0.0 - 0.7s: Waiting at 0% (strict real-only progress)
        // 0.7 - 2.7s: Real progress updates (0% -> 30% -> 72% -> 100%)
        // 2.7 - 4.0s: Done! Solid 100% green pill held steady
        // 4.0 - 5.1s: Final warning blink (1.0 <-> 0.35)
        // 5.1 - 5.7s: Smooth inward center-collapse (ScaleX 1.0 -> 0.0)
        // 5.7 - 6.0s: Hidden cleanly
        if (seconds < 0.7)
        {
            BottomProgressTrack.Visibility = Visibility.Visible;
            BottomProgressTrack.Opacity = 1.0;
            TrackCollapseScale.ScaleX = 1.0;
            BottomProgressFill.SetResourceReference(Border.BackgroundProperty, "AgentStatusWorkingBrush");
            BottomProgressFill.Width = 0.0;
            TaskPercentSubtitle.Text = "Running · 0%";
            ProgressStageCaption.Text = "Starts at 0% — advances as real progress arrives";
        }
        else if (seconds < 2.7)
        {
            BottomProgressTrack.Visibility = Visibility.Visible;
            BottomProgressTrack.Opacity = 1.0;
            TrackCollapseScale.ScaleX = 1.0;
            BottomProgressFill.SetResourceReference(Border.BackgroundProperty, "AgentStatusWorkingBrush");

            double pct;
            if (seconds < 1.35)
            {
                pct = Lerp(0.0, 0.32, EaseOutCubic(SegmentProgress(seconds, 0.7, 1.2)));
            }
            else if (seconds < 2.05)
            {
                pct = Lerp(0.32, 0.74, EaseOutCubic(SegmentProgress(seconds, 1.35, 1.85)));
            }
            else
            {
                pct = Lerp(0.74, 1.0, EaseOutCubic(SegmentProgress(seconds, 2.05, 2.55)));
            }

            BottomProgressFill.Width = TrackFullWidth * pct;
            TaskPercentSubtitle.Text = $"Running · {(int)Math.Round(pct * 100)}%";
            ProgressStageCaption.Text = "Smoothly tracks real task progress along the bottom edge";
        }
        else if (seconds < 4.0)
        {
            BottomProgressTrack.Visibility = Visibility.Visible;
            BottomProgressTrack.Opacity = 1.0;
            TrackCollapseScale.ScaleX = 1.0;
            BottomProgressFill.SetResourceReference(Border.BackgroundProperty, "AgentStatusFinishedBrush");
            BottomProgressFill.Width = TrackFullWidth;
            TaskPercentSubtitle.Text = "Done · 100%";
            ProgressStageCaption.Text = "Glows solid green when finished";
        }
        else if (seconds < 5.1)
        {
            BottomProgressTrack.Visibility = Visibility.Visible;
            TrackCollapseScale.ScaleX = 1.0;
            BottomProgressFill.SetResourceReference(Border.BackgroundProperty, "AgentStatusFinishedBrush");
            BottomProgressFill.Width = TrackFullWidth;

            var phase = (seconds - 4.0) / 0.55;
            var wave = 0.5 + (0.5 * Math.Cos(Math.PI * phase));
            BottomProgressTrack.Opacity = IsReducedMotionEnabled ? 1.0 : Lerp(0.35, 1.0, wave);
            TaskPercentSubtitle.Text = "Done · wrapping up";
            ProgressStageCaption.Text = "Gently pulses before tucking away";
        }
        else if (seconds < 5.7)
        {
            var collapse = EaseInOutCubic(SegmentProgress(seconds, 5.1, 5.65));
            BottomProgressTrack.Visibility = Visibility.Visible;
            BottomProgressFill.SetResourceReference(Border.BackgroundProperty, "AgentStatusFinishedBrush");
            BottomProgressFill.Width = TrackFullWidth;
            TrackCollapseScale.ScaleX = 1.0 - collapse;
            BottomProgressTrack.Opacity = 1.0 - collapse;
            TaskPercentSubtitle.Text = "All clear";
            ProgressStageCaption.Text = "Collapses cleanly to the center when done";
        }
        else
        {
            BottomProgressTrack.Visibility = Visibility.Collapsed;
            BottomProgressTrack.Opacity = 1.0;
            TrackCollapseScale.ScaleX = 1.0;
            BottomProgressFill.Width = 0.0;
            TaskPercentSubtitle.Text = "Idle";
            ProgressStageCaption.Text = "Collapses cleanly to the center when done";
        }
    }
}
