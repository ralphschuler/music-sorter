using System.Text.Json;

namespace MusicSorter.Core;

public sealed record ReleaseAsset(string Name, Uri Download, long Size, string? Sha256);

public sealed record StableRelease(Version Version, Uri Page, ReleaseAsset Archive,
    IReadOnlyDictionary<string, ReleaseAsset> Assets)
{
    public bool MatchesManagedPackage(string name, string? sha256, long size) =>
        name.EndsWith("-full.nupkg", StringComparison.OrdinalIgnoreCase) &&
        Assets.TryGetValue(name, out var item) && size == item.Size &&
        item.Sha256 is not null && string.Equals(item.Sha256, sha256, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Reads release metadata from the canonical public GitHub repository only.</summary>
public sealed class ReleaseUpdates(HttpClient http)
{
    public const string Repository = "https://github.com/ralphschuler/music-sorter";
    public static readonly Uri Latest = new("https://api.github.com/repos/ralphschuler/music-sorter/releases/latest");
    public static readonly Uri ReleasesPage = new(Repository + "/releases");
    public const string WindowsArchive = "music-sorter-windows-x64.zip";
    public const string MacArchive = "music-sorter-macos-arm64.zip";

    public const string LinuxX64Archive = "music-sorter-linux-x64.tar.gz";
    public const string LinuxArm64Archive = "music-sorter-linux-arm64.tar.gz";

    public async Task<StableRelease?> CheckAsync(Version installed, string archive, CancellationToken ct = default)
    {
        if (archive is not (WindowsArchive or MacArchive or LinuxX64Archive or LinuxArm64Archive))
            throw new ArgumentException("Unsupported update platform.", nameof(archive));
        using var request = new HttpRequestMessage(HttpMethod.Get, Latest);
        request.Headers.UserAgent.ParseAdd("MusicSorter-Updater/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > 1_048_576)
            throw new InvalidDataException("Release metadata is unexpectedly large.");
        // The production client also caps buffered content when Content-Length is absent.
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return ReadCandidate(document.RootElement, installed, archive);
    }

    private static StableRelease? ReadCandidate(JsonElement root, Version installed, string archive)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
            !root.TryGetProperty("prerelease", out var prerelease) || prerelease.ValueKind != JsonValueKind.False)
            return null;
        var tag = Text(root, "tag_name");
        var current = new Version(installed.Major, installed.Minor, Math.Max(0, installed.Build));
        if (tag.Length is < 6 or > 40 || tag[0] != 'v' ||
            !Version.TryParse(tag[1..], out var version) || version.Build < 0 ||
            version.Revision >= 0 || tag != "v" + version.ToString(3) || version <= current)
            return null;
        if (!root.TryGetProperty("assets", out var list) || list.ValueKind != JsonValueKind.Array)
            return null;
        var assets = new Dictionary<string, ReleaseAsset>(StringComparer.Ordinal);
        foreach (var item in list.EnumerateArray())
        {
            var name = Text(item, "name");
            if (name.Length is 0 or > 128 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ||
                name is "." or ".." || Text(item, "state") != "uploaded" ||
                !item.TryGetProperty("size", out var length) || length.ValueKind != JsonValueKind.Number ||
                !length.TryGetInt64(out var size) || size is <= 0 or > 1_073_741_824)
                continue;
            var expected = Repository + "/releases/download/" + tag + "/" + name;
            if (!string.Equals(Text(item, "browser_download_url"), expected, StringComparison.Ordinal)) continue;
            var digest = Text(item, "digest");
            var sha256 = digest.StartsWith("sha256:", StringComparison.Ordinal) && digest.Length == 71 &&
                digest[7..].All(char.IsAsciiHexDigit) ? digest[7..] : null;
            if (!assets.TryAdd(name, new ReleaseAsset(name, new Uri(expected), size, sha256)))
                throw new InvalidDataException("Release contains duplicate assets.");
        }
        if (!assets.TryGetValue(archive, out var download)) return null;
        return new StableRelease(version, new Uri(Repository + "/releases/tag/" + tag), download, assets);
    }

    private static string Text(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
