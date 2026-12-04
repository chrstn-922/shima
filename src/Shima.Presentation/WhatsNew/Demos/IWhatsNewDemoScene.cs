using Shima.Core.Contracts;

namespace Shima.Presentation.WhatsNew.Demos;

/// <summary>
/// Contract for self-contained What's New showcase mini-demos supporting both live looping
/// playback inside the app and deterministic frame-by-frame off-screen video capture.
/// </summary>
public interface IWhatsNewDemoScene : IReducedMotionAware
{
    string Slug { get; }

    double DurationSeconds { get; }

    double HeroKeyframeSeconds { get; }

    bool IsLiveLoopRunning { get; }

    double CurrentTimeSeconds { get; }

    void StartLiveLoop();

    void StopLiveLoop();

    void SeekToTime(double seconds);
}
