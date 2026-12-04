using Shima.Presentation.WhatsNew.Demos;

namespace Shima.Presentation.WhatsNew;

public sealed record WhatsNewSlideDescriptor(
    int Index,
    string Slug,
    string Title,
    string Description,
    Func<IWhatsNewDemoScene> CreateScene);

public static class WhatsNewSlideCatalog
{
    public static IReadOnlyList<WhatsNewSlideDescriptor> CreateDefaultSlides() =>
    [
        new WhatsNewSlideDescriptor(
            Index: 0,
            Slug: "01-styles-aurora-glass",
            Title: "Fresh Styles & Glowing Borders",
            Description: "Switch between solid dark and frosted glass, or turn on the new Thin and glowing Aurora borders.",
            CreateScene: static () => new StylesAuroraGlassDemo()),
        new WhatsNewSlideDescriptor(
            Index: 1,
            Slug: "02-dock-and-float",
            Title: "Float It or Snap to Any Side",
            Description: "Pull the island down to float it anywhere on your screen, push it back to dock, or snap it to the left and right edges.",
            CreateScene: static () => new DockAndFloatDemo()),
        new WhatsNewSlideDescriptor(
            Index: 2,
            Slug: "03-now-playing-live",
            Title: "Live Music & Video Bars",
            Description: "See animated sound bars while music or videos play, plus which app is playing like Spotify or YouTube. Pause it and the bars rest calmly.",
            CreateScene: static () => new NowPlayingLiveDemo()),
        new WhatsNewSlideDescriptor(
            Index: 3,
            Slug: "04-hide-for-now",
            Title: "Tuck It Away Anytime",
            Description: "Need a clear screen? Right-click the island and click 'Hide for now' to tuck it at the edge. Click or swipe it back whenever you want.",
            CreateScene: static () => new HideForNowDemo()),
        new WhatsNewSlideDescriptor(
            Index: 4,
            Slug: "05-settings-redesign",
            Title: "Cleaner Settings with Live Preview",
            Description: "Settings are grouped into clean cards with a live mini preview so you can see style changes right away.",
            CreateScene: static () => new SettingsRedesignDemo()),
        new WhatsNewSlideDescriptor(
            Index: 5,
            Slug: "06-dev-progress-bar",
            Title: "Real-Time Task Progress",
            Description: "Keep an eye on background tasks with a bottom green progress bar that fills up as work runs, glows green when done, and fades away.",
            CreateScene: static () => new DevProgressBarDemo())
    ];
}
