namespace Shima.Core.Shell;

/// <summary>
/// Deterministic Major.Minor.Patch version normalizer and single-trigger gate for the What's New showcase.
/// </summary>
public static class WhatsNewVersionGate
{
    public static string NormalizeVersion(string? rawVersion)
    {
        if (string.IsNullOrWhiteSpace(rawVersion))
        {
            return string.Empty;
        }

        var trimmed = rawVersion.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..].Trim();
        }

        var suffixIndex = trimmed.IndexOfAny(['-', '+']);
        if (suffixIndex >= 0)
        {
            trimmed = trimmed[..suffixIndex].Trim();
        }

        if (string.IsNullOrEmpty(trimmed))
        {
            return string.Empty;
        }

        var parts = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !int.TryParse(parts[0], out var major) || major < 0)
        {
            return string.Empty;
        }

        var minor = 0;
        if (parts.Length >= 2 && (!int.TryParse(parts[1], out minor) || minor < 0))
        {
            return string.Empty;
        }

        var patch = 0;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out patch) || patch < 0))
        {
            return string.Empty;
        }

        return $"{major}.{minor}.{patch}";
    }

    public static bool ShouldShowWhatsNew(string? runningVersion, string? lastSeenVersion)
    {
        var current = NormalizeVersion(runningVersion);
        if (string.IsNullOrEmpty(current))
        {
            return false;
        }

        var seen = NormalizeVersion(lastSeenVersion);
        return !string.Equals(current, seen, StringComparison.Ordinal);
    }
}
