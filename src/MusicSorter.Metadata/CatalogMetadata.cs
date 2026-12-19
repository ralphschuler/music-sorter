using System.Globalization;
using System.Text;
using System.Text.Json;
using MusicSorter.Core;

namespace MusicSorter.Metadata;

internal sealed record VerifiedRecording(Guid Id, TrackTags Tags, double? DurationSeconds, string[] Isrcs);

public sealed class CatalogMetadata
{
    private static readonly HttpClient DefaultClient = LookupTransport.Create();
    private static readonly LookupTransport DeezerLimit = new();
    private static readonly LookupTransport DiscogsLimit = new();
    private readonly MusicBrainzClient musicBrainz;
    private readonly AcoustIdClient acoustId;
    private readonly HttpClient catalog;
    private readonly Func<string?> discogsKey;
    private readonly Func<string?> acoustIdKey;
    private const string UserAgent = "MusicSorter/0.1 (+https://github.com/ralphschuler/music-sorter/issues)";

    public CatalogMetadata() : this(new(), new(), DefaultClient,
        () => Environment.GetEnvironmentVariable("DISCOGS_API_TOKEN"),
        () => Environment.GetEnvironmentVariable("ACOUSTID_API_KEY")) { }

    internal CatalogMetadata(MusicBrainzClient musicBrainz, AcoustIdClient acoustId, HttpClient catalog,
        Func<string?> discogsKey, Func<string?> acoustIdKey)
    {
        this.musicBrainz = musicBrainz;
        this.acoustId = acoustId;
        this.catalog = catalog;
        this.discogsKey = discogsKey;
        this.acoustIdKey = acoustIdKey;
    }

    public async Task<TrackTags> EnrichAsync(TrackTags current, AudioFingerprint? fingerprint, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var existingId = Guid.TryParse(current.RecordingId, out var id) ? id : (Guid?)null;
        var existingIsrc = NormalizeIsrc(current.Isrc);
        var duration = fingerprint?.DurationSeconds;
        var artist = current.Artist;
        var title = current.Title;
        VerifiedRecording? recording = null;

        var identifiedByFingerprint = false;
        if (fingerprint is not null && !string.IsNullOrWhiteSpace(acoustIdKey()))
        {
            var matches = await OptionalAsync(() => acoustId.LookupAsync(fingerprint, ct), ct).ConfigureAwait(false);
            if (matches is { Count: > 0 })
            {
                var best = matches.Max(x => x.Score);
                if (best >= .96)
                {
                    var credible = matches.Where(x => x.Score >= best - .04)
                        .Select(x => Guid.TryParse(x.RecordingId, out var value) ? value : Guid.Empty)
                        .Distinct().ToArray();
                    if (credible.Length != 1 || credible[0] == Guid.Empty ||
                        (existingId.HasValue && existingId.Value != credible[0])) return current;
                    id = credible[0];
                    identifiedByFingerprint = true;
                }
            }
        }

        if (identifiedByFingerprint || existingId.HasValue)
        {
            recording = await OptionalAsync(() => musicBrainz.GetRecordingAsync(id, ct), ct).ConfigureAwait(false);
            if (recording is null || !FitsText(current.Artist, recording.Tags.Artist) ||
                !FitsText(current.Title, recording.Tags.Title) ||
                (duration.HasValue && !MatchesDuration(duration, recording.DurationSeconds)) ||
                (existingIsrc.Length != 0 && recording.Isrcs.Length > 0 &&
                    !recording.Isrcs.Contains(existingIsrc, StringComparer.Ordinal)))
                return current;
            // An uncorroborated embedded ID with no artist/title is not sufficient.
            if (!identifiedByFingerprint && (!MatchesText(current.Artist, recording.Tags.Artist) ||
                !MatchesText(current.Title, recording.Tags.Title)) &&
                (existingIsrc.Length == 0 || !recording.Isrcs.Contains(existingIsrc, StringComparer.Ordinal)))
                return current;
            artist = Missing(artist, recording.Tags.Artist);
            title = Missing(title, recording.Tags.Title);
        }
        else if (HasSearchTerms(artist, title) && duration.HasValue)
        {
            // Search ranking is not proof. Only a recording sharing an existing local ISRC can be selected here.
            var rows = await OptionalAsync(() => musicBrainz.LookupAsync(artist, title, duration, ct), ct).ConfigureAwait(false);
            if (existingIsrc.Length != 0 && rows is not null)
            {
                var refs = rows.Where(x => MatchesText(artist, x.Artist) && MatchesText(title, x.Title) &&
                        MatchesDuration(duration, x.DurationMilliseconds / 1000d))
                    .Select(x => Guid.TryParse(x.RecordingId, out var parsed) ? parsed : Guid.Empty)
                    .Where(x => x != Guid.Empty).Distinct().Take(2).ToArray();
                if (refs.Length == 1)
                {
                    var detail = await OptionalAsync(() => musicBrainz.GetRecordingAsync(refs[0], ct), ct).ConfigureAwait(false);
                    if (detail is not null && detail.Isrcs.Contains(existingIsrc, StringComparer.Ordinal) &&
                        MatchesText(artist, detail.Tags.Artist) && MatchesText(title, detail.Tags.Title) &&
                        MatchesDuration(duration, detail.DurationSeconds))
                        recording = detail;
                }
            }
        }

        if (!HasSearchTerms(artist, title)) return current;
        var trustedIsrc = Missing(existingIsrc, recording?.Tags.Isrc ?? "");
        TrackTags? deezer = null;
        if (duration.HasValue)
        {
            // A title/artist match only identifies candidates. Require the exact trusted ISRC for a write.
            var found = await OptionalAsync(() => FindDeezerAsync(artist, title, duration.Value,
                trustedIsrc, current.Album, ct), ct).ConfigureAwait(false);
            if (trustedIsrc.Length != 0) deezer = found;
        }

        string? discogsGenre = null;
        if (duration.HasValue && discogsKey()?.Trim() is { Length: > 0 } token)
        {
            var exactAlbum = Missing(current.Album, deezer?.Album ?? "");
            var result = await OptionalAsync(() => FindDiscogsGenreAsync(artist, title, exactAlbum,
                duration.Value, token, ct), ct).ConfigureAwait(false);
            if (recording is not null || deezer is not null) discogsGenre = result;
        }

        var mb = recording?.Tags ?? new TrackTags();
        var genre = Agree(mb.Genre, discogsGenre ?? "");
        var next = current with
        {
            Artist = Missing(current.Artist, mb.Artist),
            Title = Missing(current.Title, mb.Title),
            RecordingId = Missing(current.RecordingId, mb.RecordingId),
            Isrc = Missing(current.Isrc, trustedIsrc),
            Genre = Missing(current.Genre, genre),
            Year = current.Year > 0 ? current.Year : mb.Year,
            Album = Missing(current.Album, deezer?.Album ?? ""),
            Bpm = current.Bpm > 0 || current.Id3.ContainsKey("TBPM") ? current.Bpm : deezer?.Bpm ?? 0
        };
        if (next == current) return current;

        // Preview the written ID3 fields using the same values. Unknown frames are never fabricated or edited.
        var id3 = new Dictionary<string, string>(current.Id3, StringComparer.Ordinal);
        void Add(string key, string before, string after)
        {
            if (before.Length == 0 && after.Length > 0) id3.TryAdd(key, after);
        }
        Add("TPE1", current.Artist, next.Artist);
        Add("TIT2", current.Title, next.Title);
        Add("TCON", current.Genre, next.Genre);
        Add("TALB", current.Album, next.Album);
        Add("TSRC", current.Isrc, next.Isrc);
        if (current.Year == 0 && next.Year > 0)
            id3.TryAdd("TDRC", next.Year.ToString(CultureInfo.InvariantCulture));
        if (current.Bpm == 0 && next.Bpm > 0)
            id3.TryAdd("TBPM", next.Bpm.ToString(CultureInfo.InvariantCulture));
        return next with { Id3 = id3 };
    }

    private async Task<TrackTags?> FindDeezerAsync(string artist, string title, double seconds, string isrc,
        string knownAlbum, CancellationToken ct)
    {
        using var found = await GetAsync("https://api.deezer.com/search?limit=5&q=" +
            Uri.EscapeDataString($"artist:\"{QueryText(artist)}\" track:\"{QueryText(title)}\""), DeezerLimit, null, ct)
            .ConfigureAwait(false);
        var candidates = new List<TrackTags>();
        foreach (var row in Array(found.RootElement, "data").Take(5))
        {
            if (!MatchesText(title, Text(row, "title")) || !MatchesText(artist, Nested(row, "artist", "name")) ||
                !MatchesDuration(seconds, Number(row, "duration")) ||
                !long.TryParse(TextOrNumber(row, "id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
                continue;
            if (isrc.Length == 0) continue;
            using var track = await GetAsync($"https://api.deezer.com/track/{id.ToString(CultureInfo.InvariantCulture)}",
                DeezerLimit, null, ct).ConfigureAwait(false);
            var item = track.RootElement;
            if (NormalizeIsrc(Text(item, "isrc")) != isrc || !MatchesDuration(seconds, Number(item, "duration")) ||
                !MatchesText(title, Text(item, "title")) || !MatchesText(artist, Nested(item, "artist", "name")))
                continue;
            var album = Nested(item, "album", "title");
            if (!FitsText(knownAlbum, album)) continue;
            var bpm = Number(item, "bpm");
            candidates.Add(new TrackTags { Album = album, Bpm = bpm is >= 30 and <= 350
                ? (uint)Math.Round(bpm.Value, MidpointRounding.AwayFromZero) : 0 });
        }
        if (candidates.Count == 0) return null;
        var albums = candidates.Select(x => x.Album).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var bpms = candidates.Select(x => x.Bpm).Distinct().ToArray();
        return new TrackTags { Album = albums.Length == 1 ? albums[0] : "", Bpm = bpms.Length == 1 ? bpms[0] : 0 };
    }

    private async Task<string?> FindDiscogsGenreAsync(string artist, string title, string album, double seconds,
        string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(album)) return null; // No edition guess.
        using var found = await GetAsync("https://api.discogs.com/database/search?type=release&per_page=3&artist=" +
            Uri.EscapeDataString(artist) + "&release_title=" + Uri.EscapeDataString(album) + "&track=" +
            Uri.EscapeDataString(title), DiscogsLimit, token, ct).ConfigureAwait(false);
        var genres = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Array(found.RootElement, "results").Take(3))
        {
            if (!long.TryParse(TextOrNumber(row, "id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
                continue;
            using var release = await GetAsync($"https://api.discogs.com/releases/{id.ToString(CultureInfo.InvariantCulture)}",
                DiscogsLimit, token, ct).ConfigureAwait(false);
            var data = release.RootElement;
            if (!MatchesText(album, Text(data, "title")) ||
                !Array(data, "artists").Any(x => MatchesText(artist, Text(x, "name")))) continue;
            if (Array(data, "tracklist").Count(t => MatchesText(title, Text(t, "title")) &&
                MatchesDuration(seconds, ParseDuration(Text(t, "duration")))) != 1) continue;
            foreach (var g in Array(data, "genres").Where(x => x.ValueKind == JsonValueKind.String))
                if (g.GetString()?.Trim() is { Length: > 0 } value) genres.Add(value);
        }
        return genres.Count == 1 ? genres.Single() : null;
    }

    private async Task<JsonDocument> GetAsync(string url, LookupTransport limiter, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        if (token is not null)
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Discogs", "token=" + token);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        using var response = await limiter.SendAsync(catalog, request, budget.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(budget.Token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: budget.Token).ConfigureAwait(false);
    }

    private static async Task<T?> OptionalAsync<T>(Func<Task<T>> lookup, CancellationToken ct)
    {
        try { return await lookup().ConfigureAwait(false); }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is
            (OperationCanceledException or HttpRequestException or JsonException or IOException or ArgumentException or FormatException or InvalidOperationException))
        { return default; }
    }

    internal static string NormalizeIsrc(string? value)
    {
        var normalized = (value ?? "").Trim().Replace("-", "", StringComparison.Ordinal).ToUpperInvariant();
        return normalized.Length == 12 && normalized.Take(2).All(char.IsAsciiLetter) &&
            normalized.Skip(2).Take(3).All(char.IsAsciiLetterOrDigit) &&
            normalized.Skip(5).All(char.IsAsciiDigit) ? normalized : "";
    }

    private static string Normalize(string s) => string.Join(" ", s.Normalize(NormalizationForm.FormKC).Trim()
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static bool MatchesText(string a, string b) => !string.IsNullOrWhiteSpace(a) &&
        !string.IsNullOrWhiteSpace(b) && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
    private static bool FitsText(string local, string remote) => string.IsNullOrWhiteSpace(local) || MatchesText(local, remote);
    private static bool HasSearchTerms(string a, string b) => a.Length is > 0 and <= 256 && b.Length is > 0 and <= 256 &&
        !a.Any(char.IsControl) && !b.Any(char.IsControl);
    private static string QueryText(string value) => value.Replace("\"", " ", StringComparison.Ordinal)
        .Replace("\\", " ", StringComparison.Ordinal);
    private static bool MatchesDuration(double? a, double? b) => a is > 2 && b is > 2 && Math.Abs(a.Value - b.Value) <= 2;
    private static string Missing(string existing, string incoming) => string.IsNullOrWhiteSpace(existing) ? incoming : existing;
    private static string Agree(string a, string b) => a.Length == 0 ? b : b.Length == 0 || MatchesText(a, b) ? a : "";
    private static string Text(JsonElement item, string key) => MusicBrainzClient.ReadText(item, key);
    private static string TextOrNumber(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var x) && x.ValueKind == JsonValueKind.Number
            ? x.GetRawText() : Text(item, key);
    private static double? Number(JsonElement item, string key) =>
        double.TryParse(TextOrNumber(item, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) &&
        double.IsFinite(v) ? v : null;
    private static string Nested(JsonElement item, string key, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) ? Text(value, name) : "";
    private static IEnumerable<JsonElement> Array(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().ToArray() : [];
    private static double? ParseDuration(string duration)
    {
        var parts = duration.Split(':');
        return parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var m) &&
            int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var s) && m is >= 0 and < 1440 &&
            s is >= 0 and < 60 ? 60 * m + s : null;
    }
}
