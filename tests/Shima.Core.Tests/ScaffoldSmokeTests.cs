using FluentAssertions;
using Shima.Core.Contracts;
using Shima.Core.Shell;
using Xunit;

namespace Shima.Core.Tests;

public sealed class ScaffoldSmokeTests
{
    [Fact]
    public void CoreAssembly_ShouldLoadWithoutUiOrOsDependencies()
    {
        var coreAssembly = typeof(CoreAssemblyMarker).Assembly;
        var referencedNames = coreAssembly.GetReferencedAssemblies().Select(a => a.Name).ToList();

        CoreAssemblyMarker.Layer.Should().Be("Core");
        referencedNames.Should().NotContain(name =>
            name != null && (name.Contains("PresentationFramework") || name.Contains("Shima.WindowsInterop")));
    }

    [Fact]
    public void IslandBorderStyle_AndAppPreferencesSnapshot_DefaultToClassic()
    {
        Enum.GetValues<IslandBorderStyle>().Should().Equal(
            IslandBorderStyle.Classic,
            IslandBorderStyle.ThinMono,
            IslandBorderStyle.AuroraGlow);
        new AppPreferencesSnapshot().BorderStyle.Should().Be(IslandBorderStyle.Classic);
    }

    [Fact]
    public void WhatsNewVersionGate_NormalizesVersionsAndTriggersOncePerRelease()
    {
        new AppPreferencesSnapshot().LastSeenWhatsNewVersion.Should().BeEmpty();

        WhatsNewVersionGate.NormalizeVersion("v1.1.0.0").Should().Be("1.1.0");
        WhatsNewVersionGate.NormalizeVersion("1.1.0-rc1+abc").Should().Be("1.1.0");
        WhatsNewVersionGate.NormalizeVersion("1.1").Should().Be("1.1.0");
        WhatsNewVersionGate.NormalizeVersion("   ").Should().BeEmpty();
        WhatsNewVersionGate.NormalizeVersion("not-a-version").Should().BeEmpty();

        // First install (empty lastSeen) -> show
        WhatsNewVersionGate.ShouldShowWhatsNew("1.1.0.0", "").Should().BeTrue();
        // Upgrade from 1.0.2 to 1.1.0 -> show
        WhatsNewVersionGate.ShouldShowWhatsNew("1.1.0", "1.0.2").Should().BeTrue();
        // Same release (even with 4-part assembly version) -> do NOT show again
        WhatsNewVersionGate.ShouldShowWhatsNew("1.1.0.0", "1.1.0").Should().BeFalse();
        WhatsNewVersionGate.ShouldShowWhatsNew("v1.1.0", "1.1.0.0").Should().BeFalse();
    }
}
