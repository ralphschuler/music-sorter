using MusicSorter.Core;
using MusicSorter.Metadata;
using System.Security.Cryptography;

using System.Net;

if (Array.IndexOf(args, "--licensed-fixtures") is var fixtureIndex && fixtureIndex >= 0)
{
    if (fixtureIndex + 1 == args.Length) throw new ArgumentException("Pass a local fixture manifest after --licensed-fixtures.");
    await LicensedFixtureSmoke.RunAsync(args[fixtureIndex + 1], args.Contains("--live-lookup", StringComparer.Ordinal));
    return;
}

const string fakeDigest = "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";
const string standardAssets = """
    [
      {"name":"music-sorter-windows-x64.zip","state":"uploaded","size":42,"browser_download_url":"https://github.com/ralphschuler/music-sorter/releases/download/v0.4.3/music-sorter-windows-x64.zip"},
      {"name":"music-sorter-macos-arm64.zip","state":"uploaded","size":43,"browser_download_url":"https://github.com/ralphschuler/music-sorter/releases/download/v0.4.3/music-sorter-macos-arm64.zip"},
      {"name":"music-sorter-linux-arm64.tar.gz","state":"uploaded","size":43,"browser_download_url":"https://github.com/ralphschuler/music-sorter/releases/download/v0.4.3/music-sorter-linux-arm64.tar.gz"},
      {"name":"music-sorter-linux-x64.tar.gz","state":"uploaded","size":43,"browser_download_url":"https://github.com/ralphschuler/music-sorter/releases/download/v0.4.3/music-sorter-linux-x64.tar.gz"},
      {"name":"MusicSorter.Windows-0.4.3-full.nupkg","state":"uploaded","size":44,"browser_download_url":"https://github.com/ralphschuler/music-sorter/releases/download/v0.4.3/MusicSorter.Windows-0.4.3-full.nupkg","digest":"sha256:dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd"}
    ]
    """;
var updatePayload = "{\"tag_name\":\"v0.4.3\",\"draft\":false,\"prerelease\":false,\"assets\":" + standardAssets + "}";
using var updateHttp = new HttpClient(new OfflineHandler((request, _) =>
{
    Assert(request.Method == HttpMethod.Get && request.RequestUri == ReleaseUpdates.Latest &&
        request.Headers.Authorization is null && request.Content is null, "update check only reads public repo metadata");
    return Task.FromResult(updatePayload);
}));
var updates = new ReleaseUpdates(updateHttp);
var releaseUpdate = await updates.CheckAsync(new Version(0, 4, 2, 0), ReleaseUpdates.WindowsArchive);
Assert(releaseUpdate is not null && releaseUpdate.Version.Equals(new Version(0, 4, 3)) &&
    releaseUpdate.Archive.Name == ReleaseUpdates.WindowsArchive &&
    releaseUpdate.Page.AbsoluteUri.EndsWith("/tag/v0.4.3", StringComparison.Ordinal),
    "a newer stable release offers the correct Windows ZIP");
Assert(releaseUpdate!.MatchesManagedPackage("MusicSorter.Windows-0.4.3-full.nupkg", fakeDigest, 44) &&
    !releaseUpdate.MatchesManagedPackage("MusicSorter.Windows-0.4.3-full.nupkg", fakeDigest, 45) &&
    !releaseUpdate.MatchesManagedPackage("MusicSorter.Windows-0.4.3-full.nupkg", new string('a', 64), 44) &&
    !releaseUpdate.MatchesManagedPackage(ReleaseUpdates.WindowsArchive, fakeDigest, 42),
    "managed updates require exact package, SHA-256 and length");
Assert((await updates.CheckAsync(new Version(0, 4, 2), ReleaseUpdates.MacArchive))?.Archive.Name == ReleaseUpdates.MacArchive,
    "Apple Silicon picks its own archive");
Assert(await updates.CheckAsync(new Version(0, 4, 3, 0), ReleaseUpdates.WindowsArchive) is null &&
    await updates.CheckAsync(new Version(0, 5, 0), ReleaseUpdates.WindowsArchive) is null,
    "same version and older releases cannot update");
foreach (var linux in new[] { ReleaseUpdates.LinuxX64Archive, ReleaseUpdates.LinuxArm64Archive })
{
    var candidate = await updates.CheckAsync(new Version(0, 4, 2), linux);
    Assert(candidate?.Archive.Download.AbsoluteUri == $"{ReleaseUpdates.Repository}/releases/download/v0.4.3/{linux}",
        "Linux downloads the matching architecture");
    var saved = updatePayload;
    updatePayload = saved.Replace(linux, "other.tar.gz");
    Assert(await updates.CheckAsync(new Version(0, 4, 2), linux) is null, "no cross-architecture fallback");
    updatePayload = saved;
}
var originalUpdatePayload = updatePayload;
updatePayload = updatePayload.Replace("\"prerelease\":false", "\"prerelease\":true", StringComparison.Ordinal);
Assert(await updates.CheckAsync(new Version(0, 4, 2), ReleaseUpdates.WindowsArchive) is null, "pre-releases are excluded");
updatePayload = originalUpdatePayload.Replace("\"draft\":false", "\"draft\":true", StringComparison.Ordinal);
Assert(await updates.CheckAsync(new Version(0, 4, 2), ReleaseUpdates.WindowsArchive) is null, "drafts are excluded");
updatePayload = originalUpdatePayload.Replace("https://github.com/ralphschuler/", "https://example.invalid/ralphschuler/", StringComparison.Ordinal);
Assert(await updates.CheckAsync(new Version(0, 4, 2), ReleaseUpdates.WindowsArchive) is null, "foreign domains are rejected");

var root = Directory.CreateTempSubdirectory("musicsorter-smoke-");
try
{
    var source = Directory.CreateDirectory(Path.Combine(root.FullName, "source")).FullName;
    var sub = Directory.CreateDirectory(Path.Combine(source, "sub")).FullName;
    var target = Path.Combine(root.FullName, "target");
    var a = Path.Combine(source, "a.wav");
    var b = Path.Combine(sub, "b.wav");
    var c = Path.Combine(source, "c.wav");
    WriteWave(a, 220);
    File.Copy(a, b);
    WriteWave(c, 440);
    File.WriteAllText(Path.Combine(source, "ignore.txt"), "not audio");
    var readback = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a)));

    var store = new TestTags();
    var tracks = await SortEngine.ScanAsync(source, store);
    Assert(tracks.Count == 3, "recursive scan processes three audio files");
    Assert(tracks.Single(x => x.Source == a).Sha256.Equals(readback, StringComparison.OrdinalIgnoreCase), "hash is SHA-256 of source bytes");
    var planned = SortEngine.Plan(tracks, target, "{artistInitial}/{artist}/{title}");
    Assert(planned.Count(p => p.Status == PlanStatus.Duplicate && p.Destination is null) == 1, "identical bytes collapse even under different filenames");
    var exports = planned.Where(p => p.Destination is not null).ToArray();
    Assert(exports.Length == 2 && exports.Any(p => p.Status == PlanStatus.Variant), "different bytes with the same tags remain as variants");
    Assert(exports.Select(p => p.Destination).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2, "variants never collide under a shared schema");
    Assert(!Directory.Exists(target), "preview writes nothing to the output");
    var unknown = tracks.Select(t => t with { Tags = new TrackTags() });
    var unknownPlan = SortEngine.Plan(unknown, target, "{fileName}");
    Assert(!unknownPlan.Any(p => p.Status == PlanStatus.Variant), "empty tags do not imply a matching song");
    await SortEngine.ExportAsync(source, planned, store);
    Assert(Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length == 2, "copy exports only the distinct inputs");
    Assert(File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b)), "sources remain untouched");
    var existing = exports[0].Destination!;
    File.WriteAllText(existing, "sentinel");
    try { await SortEngine.ExportAsync(source, planned, store); }
    catch (IOException) { } // A collision can be reported as a refusal.
    Assert(File.ReadAllText(existing) == "sentinel", "subsequent export never overwrites an existing destination");

    var realTags = new TagLibStore();
    var tagFixture = Path.Combine(root.FullName, "tag-fixture.wav");
    File.Copy(a, tagFixture);
    realTags.FillMissing(tagFixture, new TrackTags("Sample Artist", "Sample Title", "Sample Genre", 2024));
    realTags.FillMissing(tagFixture, new TrackTags("Do Not Replace", "Do Not Replace", "Do Not Replace", 2025));
    var actual = realTags.Read(tagFixture);
    Assert(actual is { Artist: "Sample Artist", Title: "Sample Title", Genre: "Sample Genre", Year: 2024 },
        "real tags round-trip and populated fields are preserved");
    var id3Fixture = Path.Combine(root.FullName, "id3-fixture.mp3");
    WriteMp3(id3Fixture);
    using (var media = TagLib.File.Create(id3Fixture, TagLib.ReadStyle.None))
    {
        var id3 = (TagLib.Id3v2.Tag)media.GetTag(TagLib.TagTypes.Id3v2, true);
        id3.Title = "Fixture";
        id3.BeatsPerMinute = 128;
        id3.SetTextFrame("TKEY", "Am");
        TagLib.Id3v2.UserTextInformationFrame.Get(id3, "Mix Style", true).Text = ["../Club", "Late"];
        media.Save();
    }
    var id3Tags = realTags.Read(id3Fixture);
    Assert(id3Tags.Bpm == 128 && id3Tags.Id3.GetValueOrDefault("TBPM") == "128",
        "real ID3 TBPM reads into the BPM alias and generic frame key");
    var id3Track = tracks[0] with { Source = id3Fixture, Tags = id3Tags };
    var id3Plan = SortEngine.Plan([id3Track], target, "{bpm}/{ID3:tkey}/{id3:TXXX:mix style}/{id3:TPE4}-{title}");
    var id3Parts = Path.GetRelativePath(target, id3Plan.Single().Destination!).Split(Path.DirectorySeparatorChar);
    Assert(id3Parts.SequenceEqual(new[] { "128", "Am", ".._Club + Late", "Unknown-Fixture.mp3" }),
        "generic frame lookups are case-insensitive, keep multiple values, and cannot escape a path segment");
    Assert(SortEngine.Plan([id3Track], target, "{id3:TBPM}").Single().Destination!.EndsWith("128.mp3"),
        "generic BPM frame is also usable as the file name");
    var missingTagPlan = SortEngine.Plan([id3Track], target, "{bpm}/{id3:TBPM}/{id3:TXXX:not present}");
    Assert(Path.GetRelativePath(target, missingTagPlan.Single().Destination!).Split(Path.DirectorySeparatorChar)
        .SequenceEqual(new[] { "128", "128", "Unknown.mp3" }),
        "missing ID3 values use the legacy Unknown fallback");
    try
    {
        SortEngine.Plan([id3Track], target, "C:/bad");
        throw new Exception("drive template should be rejected");
    }
    catch (ArgumentException) { }
    try
    {
        SortEngine.Plan([id3Track], target, "{id3:TOO-LONG}");
        throw new Exception("invalid ID3 frame placeholder should be rejected");
    }
    catch (ArgumentException) { }
    var mismatchTarget = Path.Combine(root.FullName, "changed-source");
    var mismatchPlan = SortEngine.Plan([tracks.Single(x => x.Source == a)], mismatchTarget, "{fileName}");
    File.AppendAllText(a, "changed after scan");
    try { await SortEngine.ExportAsync(source, mismatchPlan, store); }
    catch (IOException) { }
    Assert(!Directory.Exists(mismatchTarget) || Directory.GetFiles(mismatchTarget, "*", SearchOption.AllDirectories).Length == 0,
        "changed source is refused and no temporary output is left");
    File.Copy(b, a, overwrite: true);

    using var musicHttp = new HttpClient(new OfflineHandler(async (request, token) =>
    {
        var uri = Uri.UnescapeDataString(request.RequestUri!.Query);
        Assert(request.RequestUri.Host == "musicbrainz.org" && uri.Contains("Test Artist") &&
            uri.Contains("Test Title") && !uri.Contains(source), "MusicBrainz receives only catalog fields");
        await Task.CompletedTask;
        return """{"recordings":[{"id":"abc83ccb-10a2-49ce-be9c-eafbcfe0c714","title":"Test Title","first-release-date":"2024-02-03","score":95,"length":15000,"artist-credit":[{"name":"Test Artist","joinphrase":""}]}]}""";
    }));
    var music = await new MusicBrainzClient(musicHttp).LookupAsync("Test Artist", "Test Title", 15);
    Assert(music.Single() is { Artist: "Test Artist", Title: "Test Title", Year: 2024 },
        "MusicBrainz response becomes a review candidate");

    using var acoustIdHttp = new HttpClient(new OfflineHandler(async (request, token) =>
    {
        var payload = await request.Content!.ReadAsStringAsync(token);
        Assert(request.Method == HttpMethod.Post && request.RequestUri!.Host == "api.acoustid.org" &&
            payload.Contains("duration=15") && payload.Contains("fingerprint=AQABsynthetic_") &&
            !payload.Contains("42424242") && !payload.Contains(source),
            "AcoustID receives only its key and fingerprint lookup data, no audio or raw local words");
        return """{"status":"ok","results":[{"id":"d89766e1-6c92-478f-9f03-00bff72b22bc","score":0.95,"recordings":[{"id":"abc83ccb-10a2-49ce-be9c-eafbcfe0c714","title":"Test Title","artists":[{"name":"Test Artist"}]}]}]}""";
    }));
    var acoustId = await new AcoustIdClient(acoustIdHttp, () => "synthetic-app-key")
        .LookupAsync(new AudioFingerprint("AQABsynthetic_", 15) { Raw = [42, 42424242] });
    Assert(acoustId.Single() is { Artist: "Test Artist", Title: "Test Title", Score: .95 },
        "AcoustID response becomes a review candidate");

    const string verifiedRecording = "abc83ccb-10a2-49ce-be9c-eafbcfe0c714";
    using var recordingHttp = new HttpClient(new OfflineHandler((request, _) =>
    {
        Assert(request.RequestUri!.AbsolutePath.EndsWith(verifiedRecording), "catalog lookup resolves exact recording ID");
        return Task.FromResult("""{"id":"abc83ccb-10a2-49ce-be9c-eafbcfe0c714","title":"Test Title","first-release-date":"2024-02-03","length":15000,"isrcs":["USABC2400001"],"artist-credit":[{"name":"Test Artist"}]}""");
    }));
    using var fingerprintHttp = new HttpClient(new OfflineHandler((_, _) => Task.FromResult(
        """{"status":"ok","results":[{"id":"d89766e1-6c92-478f-9f03-00bff72b22bc","score":0.99,"recordings":[{"id":"abc83ccb-10a2-49ce-be9c-eafbcfe0c714","title":"Test Title","artists":[{"name":"Test Artist"}]}]}]}""")));
    var providerRequests = new List<string>();
    using var providerHttp = new HttpClient(new OfflineHandler((request, _) =>
    {
        var uri = request.RequestUri!;
        providerRequests.Add(uri.Host + uri.AbsolutePath);
        Assert(!Uri.UnescapeDataString(uri.AbsoluteUri).Contains(source), "provider never receives a source path");
        if (uri.Host == "api.discogs.com")
            Assert(request.Headers.Authorization?.Scheme == "Discogs" && !uri.Query.Contains("synthetic-token"),
                "Discogs token is sent in an authorization header, not the URL");
        return Task.FromResult((uri.Host, uri.AbsolutePath) switch
        {
            ("api.deezer.com", "/search") => """{"data":[{"id":42,"title":"Test Title","duration":15,"artist":{"name":"Test Artist"}}]}""",
            ("api.deezer.com", "/track/42") => """{"id":42,"title":"Test Title","duration":15,"isrc":"USABC2400001","bpm":128.0,"artist":{"name":"Test Artist"},"album":{"title":"Test Album"}}""",
            ("api.discogs.com", "/database/search") => """{"results":[{"id":17}]}""",
            ("api.discogs.com", "/releases/17") => """{"title":"Test Album","artists":[{"name":"Test Artist"}],"genres":["Electronic"],"tracklist":[{"title":"Test Title","duration":"0:15"}]}""",
            _ => throw new InvalidOperationException("Unexpected catalog route")
        });
    }));
    var metadata = new CatalogMetadata(new MusicBrainzClient(recordingHttp),
        new AcoustIdClient(fingerprintHttp, () => "synthetic-app-key"), providerHttp,
        () => "synthetic-token", () => "synthetic-app-key");
    var enoughForSorting = new TrackTags("Test Artist", "Test Title", "", 0);
    var completedTags = await metadata.EnrichAsync(enoughForSorting, new AudioFingerprint("AQABsynthetic_", 15), default);
    Assert(completedTags is { Artist: "Test Artist", Title: "Test Title", Album: "Test Album",
        Bpm: 128, Genre: "Electronic", Year: 2024, Isrc: "USABC2400001" } &&
        completedTags.Id3.GetValueOrDefault("TBPM") == "128" && providerRequests.Count == 4,
        "tracks already sortable by artist/title still gain independently confirmed tags from all configured providers");
    var librarySource = Path.Combine(source, "library-fixture.wav");
    File.Copy(a, librarySource);
    var fileHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(librarySource)));
    var enrichOutput = Path.Combine(root.FullName, "enriched-library");
    var copyPlan = SortEngine.Plan([new Track(librarySource, fileHash, completedTags)], enrichOutput, "{bpm}/{title}");
    await SortEngine.ExportAsync(source, copyPlan, realTags);
    var writtenCopy = realTags.Read(copyPlan.Single().Destination!);
    Assert(writtenCopy is { Bpm: 128, Album: "Test Album", Isrc: "USABC2400001", Genre: "Electronic" } &&
        writtenCopy.RecordingId == verifiedRecording &&
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(librarySource))) == fileHash,
        "enriched metadata is read back from the sorted copy and original bytes stay unchanged");
    File.Delete(librarySource);
    var knownVariant = enoughForSorting with { Title = "Test Title (Live)" };
    Assert(await metadata.EnrichAsync(knownVariant, new AudioFingerprint("AQABsynthetic_", 15), default) == knownVariant,
        "a fingerprint match cannot overwrite or enrich a conflicting local version");
    var enrichPath = SortEngine.Plan([tracks[0] with { Tags = completedTags }], target, "{id3:TBPM}/{album}/{title}");
    Assert(Path.GetRelativePath(target, enrichPath.Single().Destination!).Split(Path.DirectorySeparatorChar)
        .SequenceEqual(new[] { "128", "Test Album", "Test Title.wav" }),
        "enrichment runs in time for generic path tokens");

    var secondSource = Directory.CreateDirectory(Path.Combine(root.FullName, "source-2")).FullName;
    File.Copy(a, Path.Combine(secondSource, "exact.wav"));
    WriteWave(Path.Combine(secondSource, "variant.wav"), 330);
    var profileOutput = Path.Combine(root.FullName, "profile-output");
    var profile = new SortProfile(Guid.NewGuid(), "Two inputs", [source, secondSource], profileOutput,
        "{artistInitial}/{artist}/{title}");
    Environment.SetEnvironmentVariable("MUSIC_SORTER_PROFILE_DIR", Path.Combine(root.FullName, "profiles"));
    Environment.SetEnvironmentVariable("MUSIC_SORTER_INDEX_DIR", Path.Combine(root.FullName, "index"));
    SortEngine.ValidateProfileFolders(profile.Sources, profile.Output);
    await ProfileStore.SaveAsync(profile);
    await ProfileStore.SaveAsync(profile with { Name = "My test profile" });
    var loaded = (await ProfileStore.LoadAsync()).Single();
    Assert(loaded is { Name: "My test profile" } && loaded.Sources.SequenceEqual(profile.Sources) &&
        loaded.Output == profile.Output && loaded.Template == profile.Template, "profile update round-trips both inputs, one output and its pattern");
    try
    {
        SortEngine.ValidateProfileFolders([source, sub], profileOutput);
        Assert(false, "nested input paths must be rejected");
    }
    catch (Exception error) when (error is IOException or ArgumentException)
    {
        Assert(true, "nested input paths are rejected");
    }
    var allTracks = tracks.Concat(await SortEngine.ScanAsync(secondSource, store));
    var profilePlan = SortEngine.Plan(allTracks, profile.Output, profile.Template);
    Assert(profilePlan.Count(item => item.Status == PlanStatus.Duplicate) == 2 &&
        profilePlan.Count(item => item.Status == PlanStatus.Variant) == 3, "SHA-256 deduplication spans both folders and keeps three variants");
    Assert(!Directory.Exists(profileOutput), "a profile and its preview do not create the output");
    var conflict = profilePlan.First(item => item.Destination is not null).Destination!;
    Directory.CreateDirectory(Path.GetDirectoryName(conflict)!);
    File.WriteAllText(conflict, "foreign contents");
    var profileExport = await SortEngine.ExportProfileAsync(profile.Sources, profilePlan, store);
    Assert(profileExport.Count(x => x.Outcome == "Conflict") == 1 &&
        profileExport.Count(x => x.Outcome == "Copied") == 2 &&
        profileExport.Count(x => x.Outcome == "SkippedDuplicate") == 2 &&
        File.ReadAllText(conflict) == "foreign contents", "multi-source export continues after a conflict and never overwrites");
    var repeatedExport = await SortEngine.ExportProfileAsync(profile.Sources, profilePlan, store);
    Assert(repeatedExport.Count(x => x.Outcome == "AlreadyPresent") == 2,
        "an unchanged repeated profile export skips already present original bytes");

    var receiptOutput = Path.Combine(root.FullName, "receipt-output");
    var receiptProfile = profile with { Id = Guid.NewGuid(), Output = receiptOutput };
    var firstTrack = tracks.Single(t => t.Source == a);
    var addedVariant = allTracks.Single(t => t.Source.EndsWith("variant.wav"));
    var firstPlan = SortEngine.Plan([firstTrack], receiptOutput, profile.Template);
    var firstExport = await ProfileSorter.ExportAsync(receiptProfile, firstPlan, store);
    Assert(firstExport.Single().Outcome == "Copied", "initial sort publishes the first tracked copy");
    var laterPlan = SortEngine.Plan([firstTrack, addedVariant], receiptOutput, profile.Template);
    Assert(laterPlan.Single(item => item.Track.Source == a).Destination != firstPlan.Single().Destination,
        "adding a variant changes the old track's suggested destination");
    var laterExport = await ProfileSorter.ExportAsync(receiptProfile, laterPlan, store);
    Assert(laterExport.Count(item => item.Outcome == "Copied") == 1 &&
        laterExport.Count(item => item.Outcome == "AlreadyPresent") == 1 &&
        Directory.GetFiles(receiptOutput, "*", SearchOption.AllDirectories).Length == 2,
        "a valid prior receipt prevents a duplicate after adding a variant");

    var indexProgress = System.Threading.Channels.Channel.CreateUnbounded<ProfileIndexUpdate>();
    await using (var session = new ProfileIndexSession(loaded, store,
        new TestProgress<ProfileIndexUpdate>(update => indexProgress.Writer.TryWrite(update))))
    {
        session.Start();
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        while (true)
        {
            var update = await indexProgress.Reader.ReadAsync(wait.Token);
            if (!update.IsRefreshing && update.Tracks.Count == 5) break;
        }
        WriteWave(Path.Combine(secondSource, "added-live.wav"), 550);
        while (true)
        {
            var update = await indexProgress.Reader.ReadAsync(wait.Token);
            if (!update.IsRefreshing && update.Tracks.Count == 6 && update.Tracks.Any(t => t.Source.EndsWith("added-live.wav"))) break;
        }
        Assert(true, "open profile refreshes automatically when a file appears in its second input");
    }

    if (args.Contains("--fingerprint", StringComparer.Ordinal))
    {
        var tool = new ChromaprintFingerprinter();
        var first = await tool.ComputeAsync(a);
        var second = await tool.ComputeAsync(b);
        var third = await tool.ComputeAsync(c);
        Assert(first is not null && second is not null && third is not null, "fingerprinting synthetic WAV files works locally");
        Assert(first!.Value == second!.Value && first.DurationSeconds > 10, "same audio yields the same stored fingerprint");
        Assert(first.Value != third!.Value, "different synthetic audio produces a different fingerprint");
        var changedMetadata = await tool.ComputeAsync(tagFixture);
        Assert(!File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(tagFixture)) &&
            FingerprintSimilarity.Score(first, changedMetadata) >= .95,
            "same audio with different container metadata is a possible fingerprint match, not a byte match");
        Environment.SetEnvironmentVariable("MUSIC_SORTER_INDEX_DIR", Path.Combine(root.FullName, "index"));
        var fingerprintMap = new Dictionary<string, AudioFingerprint>
        {
            [tracks.Single(t => t.Source == a).Sha256] = first
        };
        await TrackIndex.SaveWithFingerprintsAsync(source, tracks, fingerprintMap);
        var snapshot = await TrackIndex.LoadAsync(source);
        Assert(snapshot?.Tracks.Count == 3 && snapshot.Fingerprints.Single().Value.Value == first.Value,
            "the local track index persists and reloads fingerprints keyed by original SHA-256");
    }
}
finally { root.Delete(recursive: true); }

static void Assert(bool pass, string message)
{
    if (!pass) throw new InvalidOperationException("FAIL: " + message);
    Console.WriteLine("PASS: " + message);
}

static void WriteWave(string path, int baseFrequency)
{
    const int rate = 11025;
    const int samples = rate * 15;
    using var writer = new BinaryWriter(File.Create(path));
    writer.Write("RIFF"u8); writer.Write(36 + samples * 2); writer.Write("WAVEfmt "u8);
    writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate);
    writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
    writer.Write("data"u8); writer.Write(samples * 2);
    for (var i = 0; i < samples; i++)
    {
        var t = (double)i / rate;
        var note = (int)(t * (baseFrequency == 220 ? 4 : 5));
        var f = baseFrequency * Math.Pow(2, ((note * (baseFrequency == 220 ? 7 : 3)) % 12) / 12.0);
        writer.Write((short)(9000 * Math.Sin(2 * Math.PI * t * f) + 5000 * Math.Sin(2 * Math.PI * t * f * 1.5)));
    }
}

static void WriteMp3(string path)
{
    // A short, deterministic MP3 generated from a 440 Hz sine wave. Keeping the
    // bytes inline means this synthetic fixture needs neither FFmpeg nor user audio.
    const string fixture = """
        SUQzBAAAAAAAIlRTU0UAAAAOAAADTGF2ZjYxLjcuMTAzAAAAAAAAAAAAAAD/+xDEAAAEdBNVVJCAMKYJrzcaIAIAAa05QAABWTo9UFAIBgkB8HwfB8oCAIBhEHwf1Ag7E4f4g3AEk/bAYDgcDgAAAAAAKIkqmRRkCOkCSBaj94UB8BMb8CKUL6gaEvwkDSoKABgwAP/7EsQCg8VYHSAd4AAomwPjQa9oTMwJALxABIYA4Hhn7vamYwOWYcQRJgwAfmBCBgYFIExgXgPFmrSVh5gghmT5xLRhfiimq9Sian4ophhAzHPemfSmaPGbjmJCuJTgm76qMNDjDh0x0//7EMQDg8UEHxgN+yJArYRigb9sSIM+gzCvG+NQzhw06xtDCeBtNcwCBm6odX5rBsmloc/X9CRBiYiZscG7xpiXDtHBX1wb/A7hiahPnCMhniMZmfmZPBiwsweMU+Af+r6KMKETDxwx//sSxAMDxQAfGA37IkC0BCQCvAAFo7M9hjCmHJNNvms0uBvzCXBwNJEBBG8mdvhrhM1ng3+v6HZEIApgPgLmAsC4YMQbRpRMKmgSPeYgIVZg+gXmAqCCYHIGJgagYg0AGL28FI0BIgEC//sQxAKABPw7SBmjgACQhaDDnmAAGC8LCjIInhXB8mWsMWMlNv3IilnHB2N5vJkAREWZhUFfljwswAOAFQxjtE1PET4BaLyT4TYyn6dQ1W6kiAQkJA1Bo99Z3iJMQU1FMy4xMDCqqqo=
        """;
    File.WriteAllBytes(path, Convert.FromBase64String(fixture));
}

sealed class TestTags : ITagStore
{
    public TrackTags Read(string path) => new("Artist", "Title", "Genre", 2026);
    public void FillMissing(string path, TrackTags proposed) { }
}


sealed class OfflineHandler(Func<HttpRequestMessage, CancellationToken, Task<string>> fixture) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        new(HttpStatusCode.OK) { Content = new StringContent(await fixture(request, cancellationToken)) };
}

sealed class TestProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
