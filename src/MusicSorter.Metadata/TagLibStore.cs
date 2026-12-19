using System.Globalization;
using MusicSorter.Core;
using TagLib.Id3v2;
using MediaFile = TagLib.File;

namespace MusicSorter.Metadata;

public sealed class TagLibStore : ITagStore
{
    public TrackTags Read(string path)
    {
        using var media = MediaFile.Create(path, TagLib.ReadStyle.None);
        var tag = media.Tag;
        return new TrackTags(First(tag.Performers), tag.Title?.Trim() ?? "", First(tag.Genres), tag.Year)
        {
            Bpm = tag.BeatsPerMinute,
            Album = tag.Album?.Trim() ?? "",
            Isrc = tag.ISRC?.Trim() ?? "",
            RecordingId = tag.MusicBrainzTrackId?.Trim() ?? "",
            Id3 = ReadId3(media)
        };
    }

    public void FillMissing(string path, TrackTags proposed)
    {
        ArgumentNullException.ThrowIfNull(proposed);
        using var media = MediaFile.Create(path, TagLib.ReadStyle.None);
        var tag = media.Tag;
        var changed = false;
        if (First(tag.Performers).Length == 0 && !string.IsNullOrWhiteSpace(proposed.Artist))
        {
            tag.Performers = [proposed.Artist.Trim()];
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(tag.Title) && !string.IsNullOrWhiteSpace(proposed.Title))
        {
            tag.Title = proposed.Title.Trim();
            changed = true;
        }
        if (First(tag.Genres).Length == 0 && !string.IsNullOrWhiteSpace(proposed.Genre))
        {
            tag.Genres = [proposed.Genre.Trim()];
            changed = true;
        }
        if (tag.Year == 0 && proposed.Year is > 0 and <= 9999)
        {
            tag.Year = proposed.Year;
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(tag.Album) && !string.IsNullOrWhiteSpace(proposed.Album))
        {
            tag.Album = proposed.Album.Trim();
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(tag.ISRC) && !string.IsNullOrWhiteSpace(proposed.Isrc))
        {
            tag.ISRC = proposed.Isrc.Trim();
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(tag.MusicBrainzTrackId) && !string.IsNullOrWhiteSpace(proposed.RecordingId))
        {
            tag.MusicBrainzTrackId = proposed.RecordingId.Trim();
            changed = true;
        }
        if (tag.BeatsPerMinute == 0 && proposed.Bpm > 0 && !ReadId3(media).ContainsKey("TBPM"))
        {
            tag.BeatsPerMinute = proposed.Bpm;
            changed = true;
        }
        if (changed)
            media.Save();
    }

    private static Dictionary<string, string> ReadId3(MediaFile media)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (media.GetTag(TagLib.TagTypes.Id3v2, false) is not TagLib.Id3v2.Tag id3)
            return fields;
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(string key, IEnumerable<string> texts)
        {
            foreach (var text in texts)
            {
                if (string.IsNullOrWhiteSpace(text)) continue;
                if (!values.TryGetValue(key, out var list)) values[key] = list = [];
                var trimmed = text.Trim();
                if (list.Count < 32 && !list.Contains(trimmed, StringComparer.Ordinal))
                    list.Add(trimmed);
            }
        }
        foreach (var frame in id3.GetFrames())
        {
            var id = frame.FrameId.ToString(TagLib.StringType.Latin1);
            var (description, texts) = frame switch
            {
                UserTextInformationFrame x => (x.Description, x.Text),
                TextInformationFrame x => (null, x.Text),
                UserUrlLinkFrame x => (x.Description, x.Text),
                UrlLinkFrame x => (null, x.Text),
                CommentsFrame x => (x.Description, new[] { x.Text }),
                UnsynchronisedLyricsFrame x => (x.Description, new[] { x.Text }),
                TermsOfUseFrame x => (x.Language, new[] { x.Text }),
                PlayCountFrame x => (null, new[] { x.PlayCount.ToString(CultureInfo.InvariantCulture) }),
                PopularimeterFrame x => (x.User, new[] { x.Rating.ToString(CultureInfo.InvariantCulture) }),
                _ => ((string?)null, Array.Empty<string>())
            };
            Add(TrackTags.Id3Key(id), texts);
            if (!string.IsNullOrWhiteSpace(description))
                Add(TrackTags.Id3Key(id, description), texts);
        }
        foreach (var (key, list) in values)
            fields[key] = string.Join(" + ", list);
        return fields;
    }

    private static string First(string[]? values) =>
        values?.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? "";
}
