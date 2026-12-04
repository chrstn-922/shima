using System.Globalization;
using System.IO;
using System.Text;

namespace Shima.Core.Contracts;

/// <summary>
/// Resolves Windows SMTC <c>SourceAppUserModelId</c> values, browser window titles, and media metadata
/// into clean human-readable media source names.
/// </summary>
public static class MediaSourceNameResolver
{
    private static readonly (string Marker, string DisplayName)[] YouTubeMusicMarkers =
    [
        ("cinhimbnkkaeohfgghhklpknlkffjgod", "YouTube Music"),
        ("music.youtube.com", "YouTube Music"),
        ("music.youtube", "YouTube Music"),
        ("youtubemusic", "YouTube Music"),
        ("youtube music", "YouTube Music"),
        ("youtube_music", "YouTube Music"),
        ("youtube-music", "YouTube Music")
    ];

    private static readonly (string Marker, string DisplayName)[] YouTubeMarkers =
    [
        ("agimnkijcaahngcdmfeangaknmldooml", "YouTube"),
        ("www.youtube.com", "YouTube"),
        ("youtube.com", "YouTube"),
        ("youtube", "YouTube")
    ];

    private static readonly (string Key, string DisplayName, string[] ProcessNames)[] BrowserDescriptors =
    [
        ("chrome", "Chrome", ["chrome"]),
        ("google.chrome", "Chrome", ["chrome"]),
        ("msedge", "Edge", ["msedge"]),
        ("microsoft.microsoftedge", "Edge", ["msedge"]),
        ("microsoft.edge", "Edge", ["msedge"]),
        ("brave", "Brave", ["brave"]),
        ("bravesoftware.brave", "Brave", ["brave"]),
        ("firefox", "Firefox", ["firefox"]),
        ("mozilla.firefox", "Firefox", ["firefox"]),
        ("308046b0af4a39cb", "Firefox", ["firefox"]),
        ("opera", "Opera", ["opera"]),
        ("operasoftware", "Opera", ["opera"]),
        ("vivaldi", "Vivaldi", ["vivaldi"]),
        ("arc", "Arc", ["Arc", "arc"]),
        ("thebrowsercompany.arc", "Arc", ["Arc", "arc"])
    ];

    private static readonly (string Key, string DisplayName)[] KnownAppMappings =
    [
        ("spotifyab.spotifymusic", "Spotify"),
        ("spotify", "Spotify"),
        ("appleinc.applemusicwin", "Apple Music"),
        ("applemusic", "Apple Music"),
        ("apple music", "Apple Music"),
        ("tidalplayer", "TIDAL"),
        ("tidal", "TIDAL"),
        ("amazonmusic", "Amazon Music"),
        ("amazon music", "Amazon Music"),
        ("amazon.music", "Amazon Music"),
        ("soundcloud", "SoundCloud"),
        ("videolan.vlc", "VLC"),
        ("vlc", "VLC"),
        ("foobar2000", "foobar2000"),
        ("microsoft.zunemusic", "Media Player"),
        ("zunemusic", "Media Player"),
        ("wmplayer", "Media Player"),
        ("windowsmediaplayer", "Media Player"),
        ("windows media player", "Media Player"),
        ("microsoft.windowsmediaplayer", "Media Player"),
        ("com.squirrel.discord.discord", "Discord"),
        ("discordcanary", "Discord"),
        ("discordptb", "Discord"),
        ("discord", "Discord")
    ];

    private static readonly HashSet<string> ReverseDnsPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "org", "net", "io", "app", "dev", "co", "uk", "de", "jp", "tv", "squirrel"
    };

    private static readonly HashSet<string> GenericEntryTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "application", "main", "entry", "desktop", "client", "win", "win32", "uwp"
    };

    /// <summary>
    /// Resolves a clean display name for the media source, returning <c>null</c> when the source ID
    /// is empty or cannot be identified meaningfully.
    /// </summary>
    public static string? ResolveSourceAppName(
        string? sourceAppId,
        string? title = null,
        string? artist = null,
        string? albumTitle = null,
        string? browserWindowTitle = null)
    {
        if (string.IsNullOrWhiteSpace(sourceAppId))
        {
            return null;
        }

        var trimmed = sourceAppId.Trim();
        var lower = trimmed.ToLowerInvariant();

        // Explicit YouTube Music PWA / Chrome / Edge app IDs
        foreach (var (marker, displayName) in YouTubeMusicMarkers)
        {
            if (lower.Contains(marker, StringComparison.Ordinal))
            {
                return displayName;
            }
        }

        // Explicit YouTube PWA / Chrome / Edge app IDs
        foreach (var (marker, displayName) in YouTubeMarkers)
        {
            if (ContainsMarkerToken(lower, marker))
            {
                return displayName;
            }
        }

        // Browser sessions: inspect browser window title and metadata before falling back to browser name
        if (TryGetBrowserInfo(trimmed, out var browserName, out _))
        {
            var webMediaSource = DetectWebMediaSource(browserWindowTitle, title, artist, albumTitle);
            return webMediaSource ?? browserName;
        }

        var extractedCore = ExtractAppCoreToken(trimmed);
        var coreLower = extractedCore.ToLowerInvariant();

        foreach (var (key, displayName) in KnownAppMappings)
        {
            if (MatchesKnownApp(lower, coreLower, key))
            {
                return displayName;
            }
        }

        return FormatGenericAppName(extractedCore, trimmed);
    }

    /// <summary>
    /// Determines whether <paramref name="sourceAppId"/> belongs to a supported web browser
    /// whose window title should be inspected for YouTube / YouTube Music tabs.
    /// </summary>
    public static bool TryGetBrowserInfo(
        string? sourceAppId,
        out string browserDisplayName,
        out string[] processNames)
    {
        browserDisplayName = string.Empty;
        processNames = [];

        if (string.IsNullOrWhiteSpace(sourceAppId))
        {
            return false;
        }

        var trimmed = sourceAppId.Trim();
        var coreLower = ExtractAppCoreToken(trimmed).ToLowerInvariant();
        var fullLower = trimmed.ToLowerInvariant();

        // Strip Chrome/Edge/Brave/Opera PWA suffix (e.g. "Chrome._crx_abcd" -> "chrome")
        var crxIndex = coreLower.IndexOf("._crx_", StringComparison.Ordinal);
        var browserToken = crxIndex >= 0 ? coreLower[..crxIndex] : coreLower;

        foreach (var (key, displayName, procs) in BrowserDescriptors)
        {
            if (string.Equals(browserToken, key, StringComparison.Ordinal) ||
                string.Equals(fullLower, key, StringComparison.Ordinal) ||
                browserToken.StartsWith(key + ".", StringComparison.Ordinal) ||
                fullLower.StartsWith(key + "_", StringComparison.Ordinal))
            {
                browserDisplayName = displayName;
                processNames = procs;
                return true;
            }
        }

        return false;
    }

    private static string? DetectWebMediaSource(
        string? browserWindowTitle,
        string? title,
        string? artist,
        string? albumTitle)
    {
        if (ContainsPhrase(browserWindowTitle, "youtube music"))
        {
            return "YouTube Music";
        }

        if (ContainsPhrase(title, "youtube music") ||
            ContainsPhrase(artist, "youtube music") ||
            ContainsPhrase(albumTitle, "youtube music"))
        {
            return "YouTube Music";
        }

        if (ContainsPhrase(browserWindowTitle, "youtube"))
        {
            return "YouTube";
        }

        if (ContainsPhrase(title, "youtube") ||
            ContainsPhrase(artist, "youtube") ||
            ContainsPhrase(albumTitle, "youtube"))
        {
            return "YouTube";
        }

        return null;
    }

    private static bool ContainsPhrase(string? text, string phrase)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return text.Contains(phrase, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsMarkerToken(string lowerAumid, string marker)
    {
        if (marker.Contains('.', StringComparison.Ordinal) || marker.Length > 12)
        {
            return lowerAumid.Contains(marker, StringComparison.Ordinal);
        }

        var idx = lowerAumid.IndexOf(marker, StringComparison.Ordinal);
        while (idx >= 0)
        {
            var beforeOk = idx == 0 || !char.IsLetterOrDigit(lowerAumid[idx - 1]);
            var afterIdx = idx + marker.Length;
            var afterOk = afterIdx >= lowerAumid.Length || !char.IsLetterOrDigit(lowerAumid[afterIdx]);
            if (beforeOk && afterOk)
            {
                return true;
            }

            idx = lowerAumid.IndexOf(marker, idx + 1, StringComparison.Ordinal);
        }

        return false;
    }

    private static bool MatchesKnownApp(string fullLower, string coreLower, string key)
    {
        if (string.Equals(coreLower, key, StringComparison.Ordinal) ||
            string.Equals(fullLower, key, StringComparison.Ordinal))
        {
            return true;
        }

        if (key.Contains('.', StringComparison.Ordinal) || key.Contains(' ', StringComparison.Ordinal))
        {
            return coreLower.Contains(key, StringComparison.Ordinal) ||
                   fullLower.Contains(key, StringComparison.Ordinal);
        }

        // Check individual dot/space segments of extracted core (e.g. "com.squirrel.Discord.Discord")
        var segments = coreLower.Split(['.', '_', '-', ' '], StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (string.Equals(segment, key, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string ExtractAppCoreToken(string raw)
    {
        var token = raw.Trim();

        // Strip file path if an executable path was passed
        if (token.Contains('\\', StringComparison.Ordinal) || token.Contains('/', StringComparison.Ordinal))
        {
            var fileName = Path.GetFileName(token);
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                token = fileName;
            }
        }

        // Strip Microsoft Store entry suffix (!App or !<entry>)
        var bangIndex = token.IndexOf('!', StringComparison.Ordinal);
        if (bangIndex > 0)
        {
            token = token[..bangIndex];
        }

        // Strip trailing package family publisher hash (_8wekyb3d8bbwe etc.)
        var underscoreIdx = token.LastIndexOf('_');
        if (underscoreIdx > 0)
        {
            var suffix = token[(underscoreIdx + 1)..];
            if (LooksLikePackageFamilyHash(suffix))
            {
                token = token[..underscoreIdx];
            }
        }

        if (token.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            token = token[..^4];
        }

        return token.Trim();
    }

    private static bool LooksLikePackageFamilyHash(string suffix)
    {
        if (suffix.Length is < 8 or > 16)
        {
            return false;
        }

        var hasDigit = false;
        var hasLetter = false;
        foreach (var ch in suffix)
        {
            if (!char.IsLetterOrDigit(ch))
            {
                return false;
            }

            if (char.IsDigit(ch))
            {
                hasDigit = true;
            }
            else
            {
                hasLetter = true;
            }
        }

        return hasDigit && hasLetter;
    }

    private static string? FormatGenericAppName(string extractedCore, string rawInput)
    {
        if (string.IsNullOrWhiteSpace(extractedCore))
        {
            return null;
        }

        var trimmedRaw = rawInput.Trim().Trim('{', '}');
        if (Guid.TryParse(trimmedRaw, out _) || IsOpaqueHexString(extractedCore))
        {
            return null;
        }

        var candidate = extractedCore;

        // Strip reverse-DNS / publisher prefix segments (e.g. "com.plexamp.Plexamp" -> "Plexamp")
        if (candidate.Contains('.', StringComparison.Ordinal))
        {
            var parts = candidate.Split('.', StringSplitOptions.RemoveEmptyEntries)
                .SkipWhile(ReverseDnsPrefixes.Contains)
                .ToArray();

            if (parts.Length == 0)
            {
                return null;
            }

            candidate = parts[^1];
            if (GenericEntryTokens.Contains(candidate) && parts.Length >= 2)
            {
                candidate = parts[^2];
            }
        }

        var words = SplitIntoWords(candidate);
        if (words.Count == 0)
        {
            return null;
        }

        var textInfo = CultureInfo.InvariantCulture.TextInfo;
        var formattedWords = new List<string>(words.Count);
        foreach (var word in words)
        {
            if (word.All(char.IsDigit))
            {
                formattedWords.Add(word);
                continue;
            }

            formattedWords.Add(textInfo.ToTitleCase(word.ToLowerInvariant()));
        }

        var result = string.Join(' ', formattedWords).Trim();
        if (result.Length < 2 ||
            result.All(char.IsDigit) ||
            string.Equals(result, "Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return result;
    }

    private static bool IsOpaqueHexString(string value)
    {
        if (value.Length < 8)
        {
            return false;
        }

        var hasHexLetters = false;
        foreach (var ch in value)
        {
            if (!Uri.IsHexDigit(ch))
            {
                return false;
            }

            if (char.IsLetter(ch))
            {
                hasHexLetters = true;
            }
        }

        return hasHexLetters;
    }

    private static List<string> SplitIntoWords(string input)
    {
        var words = new List<string>();
        var current = new StringBuilder();

        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (!char.IsLetterOrDigit(ch))
            {
                if (current.Length > 0)
                {
                    words.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            if (current.Length > 0)
            {
                var prev = current[^1];
                var isLowerToUpper = char.IsLower(prev) && char.IsUpper(ch);
                var isAcronymBoundary = i + 1 < input.Length &&
                    char.IsUpper(prev) &&
                    char.IsUpper(ch) &&
                    char.IsLower(input[i + 1]);

                if (isLowerToUpper || isAcronymBoundary)
                {
                    words.Add(current.ToString());
                    current.Clear();
                }
            }

            current.Append(ch);
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return words;
    }
}
