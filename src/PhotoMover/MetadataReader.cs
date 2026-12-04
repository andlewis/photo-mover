using System.Globalization;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;
using MetadataExtractor.Formats.Xmp;

namespace PhotoMover;

/// <summary>Works out when a photo or video was taken.</summary>
internal static class MetadataReader
{
    // QuickTime writes 1904-01-01 when a camera has no clock set, and EXIF predates nothing
    // older than the 1990s, so anything this early is a placeholder rather than a real date.
    private static readonly DateTime Earliest = new(1905, 1, 1);

    private static readonly string[] XmpDateProperties =
        ["exif:DateTimeOriginal", "xmp:CreateDate", "photoshop:DateCreated"];

    /// <param name="useFileDate">Fall back to the file's own timestamp when nothing better exists.</param>
    /// <param name="now">Dates later than this are treated as corrupt.</param>
    public static MediaMetadata Read(string path, bool useFileDate, DateTime now)
    {
        var latest = now.AddDays(1);
        bool Plausible(DateTime date) => date >= Earliest && date <= latest;

        var directories = ReadDirectories(path);
        var camera = Camera(directories);

        foreach (var candidate in EmbeddedDates(directories))
        {
            if (Plausible(candidate.Date))
            {
                return new MediaMetadata(candidate, camera);
            }
        }

        if (FileNameDate.TryParse(path, out var fromName) && Plausible(fromName))
        {
            return new MediaMetadata(new Capture(fromName, DateSource.FileName), camera);
        }

        if (useFileDate && FileSystemDate(path) is { } fromFile && Plausible(fromFile))
        {
            return new MediaMetadata(new Capture(fromFile, DateSource.FileSystem), camera);
        }

        return new MediaMetadata(null, camera);
    }

    private static IReadOnlyList<MetadataExtractor.Directory> ReadDirectories(string path)
    {
        try
        {
            return ImageMetadataReader.ReadMetadata(path);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Corrupt, truncated, locked or simply unsupported: the file name may still date it,
            // and one bad file must not end a run over thousands of good ones.
            return [];
        }
    }

    /// <summary>Every date the metadata offers, in order of how well it reflects the moment of capture.</summary>
    private static IEnumerable<Capture> EmbeddedDates(IReadOnlyList<MetadataExtractor.Directory> directories)
    {
        foreach (var exif in directories.OfType<ExifSubIfdDirectory>())
        {
            if (exif.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var original))
            {
                yield return new Capture(WallClock(original), DateSource.ExifOriginal);
            }
        }

        foreach (var exif in directories.OfType<ExifSubIfdDirectory>())
        {
            if (exif.TryGetDateTime(ExifDirectoryBase.TagDateTimeDigitized, out var digitized))
            {
                yield return new Capture(WallClock(digitized), DateSource.ExifDigitized);
            }
        }

        // Apple records the local time of the recording along with its UTC offset. The local
        // reading is the one that says which day the video belongs to.
        foreach (var quickTime in directories.OfType<QuickTimeMetadataHeaderDirectory>())
        {
            var value = quickTime.GetObject(QuickTimeMetadataHeaderDirectory.TagCreationDate);
            if (value is DateTime dateTime)
            {
                yield return new Capture(WallClock(dateTime), DateSource.QuickTimeCreationDate);
            }
            else if (TryParseIsoWallClock(value?.ToString(), out var parsed))
            {
                yield return new Capture(parsed, DateSource.QuickTimeCreationDate);
            }
        }

        foreach (var xmp in directories.OfType<XmpDirectory>())
        {
            var properties = xmp.GetXmpProperties();
            foreach (var name in XmpDateProperties)
            {
                if (properties.TryGetValue(name, out var value) && TryParseIsoWallClock(value, out var parsed))
                {
                    yield return new Capture(parsed, DateSource.Xmp);
                }
            }
        }

        // The movie header stores UTC. Without converting, an evening recording lands on the next day.
        foreach (var header in directories.OfType<QuickTimeMovieHeaderDirectory>())
        {
            if (header.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out var created))
            {
                var local = DateTime.SpecifyKind(created, DateTimeKind.Utc).ToLocalTime();
                yield return new Capture(WallClock(local), DateSource.QuickTimeHeader);
            }
        }

        // Last, because editing software rewrites this one every time the file is saved.
        foreach (var exif in directories.OfType<ExifIfd0Directory>())
        {
            if (exif.TryGetDateTime(ExifDirectoryBase.TagDateTime, out var modified))
            {
                yield return new Capture(WallClock(modified), DateSource.ExifModified);
            }
        }
    }

    /// <summary>
    /// Reads the date and time as written in an ISO 8601 value, ignoring any UTC offset:
    /// <c>2023-05-06T21:30:00-0600</c> is 21:30 on the 6th wherever this program runs.
    /// </summary>
    internal static bool TryParseIsoWallClock(string? text, out DateTime date)
    {
        ReadOnlySpan<char> value = text.AsSpan().Trim();
        (int Length, string Format)[] shapes =
        [
            (19, "yyyy-MM-dd'T'HH:mm:ss"),
            (16, "yyyy-MM-dd'T'HH:mm"),
            (10, "yyyy-MM-dd"),
        ];

        foreach (var (length, format) in shapes)
        {
            if (value.Length >= length && DateTime.TryParseExact(
                    value[..length], format, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            {
                return true;
            }
        }

        date = default;
        return false;
    }

    private static string? Camera(IReadOnlyList<MetadataExtractor.Directory> directories)
    {
        foreach (var exif in directories.OfType<ExifIfd0Directory>())
        {
            if (CameraName(exif.GetString(ExifDirectoryBase.TagMake), exif.GetString(ExifDirectoryBase.TagModel)) is { } name)
            {
                return name;
            }
        }

        foreach (var quickTime in directories.OfType<QuickTimeMetadataHeaderDirectory>())
        {
            if (CameraName(
                    quickTime.GetString(QuickTimeMetadataHeaderDirectory.TagMake),
                    quickTime.GetString(QuickTimeMetadataHeaderDirectory.TagModel)) is { } name)
            {
                return name;
            }
        }

        return null;
    }

    internal static string? CameraName(string? make, string? model)
    {
        make = make?.Trim();
        model = model?.Trim();
        if (string.IsNullOrEmpty(model))
        {
            return string.IsNullOrEmpty(make) ? null : make;
        }

        // Many makers repeat themselves: "Canon" + "Canon EOS 5D".
        return string.IsNullOrEmpty(make) || model.StartsWith(make, StringComparison.OrdinalIgnoreCase)
            ? model
            : $"{make} {model}";
    }

    private static DateTime? FileSystemDate(string path)
    {
        try
        {
            // Copying a file resets its creation time but keeps its modified time, and editing
            // does the reverse, so the earlier of the two is the closer guess.
            var created = File.GetCreationTime(path);
            var modified = File.GetLastWriteTime(path);
            return WallClock(created < modified ? created : modified);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static DateTime WallClock(DateTime date) => DateTime.SpecifyKind(date, DateTimeKind.Unspecified);
}
