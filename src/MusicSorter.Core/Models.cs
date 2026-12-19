namespace MusicSorter.Core;

public record TrackTags(string Artist = "", string Title = "", string Genre = "", uint Year = 0)
{
    public uint Bpm { get; init; }
    public string Album { get; init; } = "";
    public string Isrc { get; init; } = "";
    public string RecordingId { get; init; } = "";
    public Dictionary<string, string> Id3 { get; init; } = new(StringComparer.Ordinal);

    public static string Id3Key(string id, string? description = null) =>
        description is null ? id.ToUpperInvariant() : id.ToUpperInvariant() + ":" + description.Trim().ToUpperInvariant();
}

/// <summary>Metadata adapters must support concurrent reads. Export writes are sequential.</summary>
public interface ITagStore
{
    TrackTags Read(string path);
    void FillMissing(string path, TrackTags proposed);
}

public record Track(string Source, string Sha256, TrackTags Tags);

public enum PlanStatus { Ready, Variant, Duplicate }

public record PlanItem(Track Track, string? Destination, PlanStatus Status)
{
    // Retain the chosen root, which cannot otherwise be inferred from an expanded path.
    internal string? OutputRoot { get; init; }
}

public record ProfileExportResult(PlanItem Item, string Outcome, string? Message = null);
