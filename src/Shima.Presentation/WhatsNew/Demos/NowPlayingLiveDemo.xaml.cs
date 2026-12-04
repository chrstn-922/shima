using System.Windows.Controls;
using Shima.Widgets.NowPlaying.Views;

namespace Shima.Presentation.WhatsNew.Demos;

public partial class NowPlayingLiveDemo : WhatsNewDemoSceneBase
{
    public NowPlayingLiveDemo()
    {
        InitializeComponent();
        ExpandedAuroraHalo.Effect = CreateAuroraOuterGlowEffect(0.9);
        SeekToTime(HeroKeyframeSeconds);
    }

    public override string Slug => "03-now-playing-live";

    public override double DurationSeconds => 6.0;

    public override double HeroKeyframeSeconds => 1.5;

    public AudioWaveformVisualizer WaveformVisualizer => LiveWaveform;

    protected override void OnReducedMotionUpdated(bool isReducedMotion)
    {
        LiveWaveform.IsReducedMotionEnabled = isReducedMotion;
    }

    protected override void RenderAtTime(double seconds)
    {
        LiveWaveform.IsAuroraGlowActive = true;
        LiveWaveform.IsReducedMotionEnabled = IsReducedMotionEnabled;

        // 0.0 - 2.4s: Spotify playing (animated Aurora bars)
        // 2.4 - 4.4s: YouTube playing (animated Aurora bars)
        // 4.4 - 6.0s: Paused (bars settle calmly to resting height)
        if (seconds < 2.4)
        {
            AlbumArtBox.SetResourceReference(Border.BackgroundProperty, "ShowcaseAlbumArtPrimaryBrush");
            TrackTitleText.Text = "Midnight City";
            ArtistSubtitleText.Text = "M83 — Hurry Up, We're Dreaming";
            MediaSourceBadgeText.Text = "Spotify";
            TransportStatusText.Text = "Playing";
            DemoCaptionText.Text = "Animated Aurora sound bars · Playing on Spotify";
            TrackProgressFill.Width = Lerp(76.0, 146.0, SegmentProgress(seconds, 0.0, 2.4));
            LiveWaveform.IsPlaying = true;
        }
        else if (seconds < 4.4)
        {
            AlbumArtBox.SetResourceReference(Border.BackgroundProperty, "ShowcaseAlbumArtSecondaryBrush");
            TrackTitleText.Text = "Synthwave Focus Stream";
            ArtistSubtitleText.Text = "Lofi Girl — Live Session";
            MediaSourceBadgeText.Text = "YouTube";
            TransportStatusText.Text = "Playing";
            DemoCaptionText.Text = "Works for videos too · Playing on YouTube";
            TrackProgressFill.Width = Lerp(92.0, 178.0, SegmentProgress(seconds, 2.4, 4.4));
            LiveWaveform.IsPlaying = true;
        }
        else
        {
            AlbumArtBox.SetResourceReference(Border.BackgroundProperty, "ShowcaseAlbumArtSecondaryBrush");
            TrackTitleText.Text = "Synthwave Focus Stream";
            ArtistSubtitleText.Text = "Lofi Girl — Live Session";
            MediaSourceBadgeText.Text = "YouTube";
            TransportStatusText.Text = "Paused";
            DemoCaptionText.Text = "Paused — bars rest calmly until playback resumes";
            TrackProgressFill.Width = 178.0;
            LiveWaveform.IsPlaying = false;
        }

        LiveWaveform.ApplyDeterministicSampleTime(seconds);
    }
}
