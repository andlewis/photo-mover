using System.Collections.Frozen;

namespace PhotoMover;

internal enum MediaKind
{
    Photo,
    Video,
}

/// <summary>Where a capture date came from, most trustworthy first.</summary>
internal enum DateSource
{
    ExifOriginal,
    ExifDigitized,
    QuickTimeCreationDate,
    Xmp,
    QuickTimeHeader,
    ExifModified,
    FileName,
    FileSystem,
}

internal readonly record struct Capture(DateTime Date, DateSource Source);

internal sealed record MediaMetadata(Capture? Capture, string? Camera);

internal static class MediaTypes
{
    private static readonly FrozenDictionary<string, MediaKind> Kinds = BuildKinds();

    /// <summary>
    /// Files that describe a photo rather than being one (edits, ratings, thumbnails).
    /// They follow the photo they belong to and are never filed on their own.
    /// </summary>
    private static readonly FrozenSet<string> SidecarExtensions =
        new[] { ".aae", ".xmp", ".thm" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyCollection<string> Sidecars => SidecarExtensions;

    public static bool TryGetKind(string path, out MediaKind kind) =>
        Kinds.TryGetValue(Path.GetExtension(path), out kind);

    public static bool IsSidecar(string path) => SidecarExtensions.Contains(Path.GetExtension(path));

    private static FrozenDictionary<string, MediaKind> BuildKinds()
    {
        string[] photos =
        [
            ".jpg", ".jpeg", ".jpe", ".heic", ".heif", ".avif", ".png", ".gif", ".webp", ".bmp", ".tif", ".tiff",
            ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf", ".pef", ".srw",
        ];
        string[] videos = [".mov", ".mp4", ".m4v", ".3gp", ".avi", ".mkv", ".mts", ".m2ts", ".wmv"];

        var kinds = new Dictionary<string, MediaKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var extension in photos)
        {
            kinds[extension] = MediaKind.Photo;
        }

        foreach (var extension in videos)
        {
            kinds[extension] = MediaKind.Video;
        }

        return kinds.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
