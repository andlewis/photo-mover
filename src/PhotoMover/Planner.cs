using System.IO.Enumeration;

namespace PhotoMover;

public enum ConflictPolicy
{
    /// <summary>Keep both: the newcomer becomes <c>name (2).jpg</c>.</summary>
    Rename,

    /// <summary>Leave the newcomer where it is.</summary>
    Skip,

    /// <summary>Replace whatever is at the destination.</summary>
    Overwrite,
}

internal sealed record OrganizeOptions(string Source, string Destination, FolderPattern Pattern)
{
    public bool Copy { get; init; }
    public bool Recursive { get; init; } = true;
    public ConflictPolicy OnConflict { get; init; } = ConflictPolicy.Rename;
    public bool PruneDuplicates { get; init; }
    public bool UseFileDate { get; init; }
    public bool DryRun { get; init; }
}

public enum PlanAction
{
    /// <summary>Move or copy to a free destination path.</summary>
    Transfer,

    /// <summary>Move or copy over a different file that has the same name.</summary>
    Replace,

    /// <summary>A different file has the name, and the policy is to leave the newcomer behind.</summary>
    SkipExisting,

    /// <summary>The destination already holds this exact file; the source is left alone.</summary>
    SkipDuplicate,

    /// <summary>The destination already holds this exact file; the source copy is deleted.</summary>
    PruneDuplicate,

    /// <summary>The file is already where the pattern puts it.</summary>
    InPlace,

    /// <summary>No capture date could be found, so there is nowhere to file it.</summary>
    Undated,
}

/// <param name="Kind">Null for a sidecar, which travels with the photo it describes.</param>
/// <param name="Renamed">The destination name differs from the source name to avoid a clash.</param>
internal sealed record PlanItem(
    string Source,
    long Size,
    MediaKind? Kind,
    Capture? Capture,
    PlanAction Action,
    string? Destination,
    bool Renamed = false)
{
    public bool IsSidecar => Kind is null;
}

internal sealed record ScanResult(
    IReadOnlyList<(string Path, long Size, MediaKind Kind)> Media,
    IReadOnlyDictionary<string, (string Path, long Size)> Sidecars,
    int OtherFiles)
{
    public long MediaBytes => Media.Sum(m => m.Size);
}

/// <param name="Items">In the order they must be carried out.</param>
internal sealed record Plan(IReadOnlyList<PlanItem> Items);

/// <summary>Decides what happens to every file before anything is touched.</summary>
internal static class Planner
{
    public static ScanResult Scan(OrganizeOptions options, Action<int>? onMediaFound = null, CancellationToken cancellation = default)
    {
        // Sorting into a subfolder of the source must not pick up what has already been sorted.
        var excluded = FileSystem.IsInside(options.Destination, options.Source) ? options.Destination : null;

        var files = new FileSystemEnumerable<(string Path, long Size)>(
            options.Source,
            (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.Length),
            new EnumerationOptions
            {
                RecurseSubdirectories = options.Recursive,
                IgnoreInaccessible = true,
                AttributesToSkip = 0,
            })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                excluded is null || !FileSystem.SamePath(entry.ToFullPath(), excluded),
        };

        var media = new List<(string Path, long Size, MediaKind Kind)>();
        // Keyed without regard to case so "IMG_1.AAE" is found for "IMG_1.jpg" on every platform.
        var sidecars = new Dictionary<string, (string Path, long Size)>(StringComparer.OrdinalIgnoreCase);
        var other = 0;
        foreach (var (path, size) in files)
        {
            cancellation.ThrowIfCancellationRequested();

            // "._name" files are macOS resource forks: they borrow the photo's extension but hold no image.
            if (Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal))
            {
                other++;
            }
            else if (MediaTypes.TryGetKind(path, out var kind))
            {
                media.Add((path, size, kind));
                onMediaFound?.Invoke(media.Count);
            }
            else if (MediaTypes.IsSidecar(path))
            {
                sidecars[path] = (path, size);
            }
            else
            {
                other++;
            }
        }

        // The file system returns entries in no particular order; the plan should not depend on it.
        media.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return new ScanResult(media, sidecars, other);
    }

    public static async Task<Plan> BuildAsync(
        OrganizeOptions options,
        ScanResult scan,
        Action? onDateRead = null,
        Action? onPlaced = null,
        CancellationToken cancellation = default)
    {
        var now = DateTime.Now;
        var metadata = new MediaMetadata[scan.Media.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, metadata.Length),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 8),
                CancellationToken = cancellation,
            },
            (i, _) =>
            {
                metadata[i] = MetadataReader.Read(scan.Media[i].Path, options.UseFileDate, now);
                onDateRead?.Invoke();
                return ValueTask.CompletedTask;
            });

        return new Resolver(options, scan.Sidecars).Resolve(scan.Media, metadata, onPlaced, cancellation);
    }

    /// <summary>
    /// Assigns destinations one file at a time, remembering what earlier files in the same run
    /// have claimed so two sources never land on one path unnoticed.
    /// </summary>
    private sealed class Resolver(OrganizeOptions options, IReadOnlyDictionary<string, (string Path, long Size)> sidecars)
    {
        // Destination path -> the source that will occupy it once the plan has run.
        private readonly Dictionary<string, string> _claimed = new(FileSystem.PathComparer);
        private readonly HashSet<string> _sidecarsTaken = new(FileSystem.PathComparer);
        private readonly List<PlanItem> _items = [];

        public Plan Resolve(
            IReadOnlyList<(string Path, long Size, MediaKind Kind)> media,
            MediaMetadata[] metadata,
            Action? onPlaced,
            CancellationToken cancellation)
        {
            for (var i = 0; i < media.Count; i++, onPlaced?.Invoke())
            {
                cancellation.ThrowIfCancellationRequested();
                var (path, size, kind) = media[i];
                if (metadata[i].Capture is not { } capture)
                {
                    _items.Add(new PlanItem(path, size, kind, null, PlanAction.Undated, null));
                    continue;
                }

                var folder = Path.Combine(options.Destination, options.Pattern.Format(capture.Date, kind, metadata[i].Camera));
                var item = Place(path, size, kind, capture, Path.Combine(folder, Path.GetFileName(path)));
                _items.Add(item);

                if (item.Action is PlanAction.Transfer or PlanAction.Replace or PlanAction.PruneDuplicate)
                {
                    AddSidecars(item);
                }
            }

            return new Plan(_items);
        }

        private void AddSidecars(PlanItem primary)
        {
            var sourceFolder = Path.GetDirectoryName(primary.Source)!;
            var sourceName = Path.GetFileName(primary.Source);
            var sourceStem = Path.GetFileNameWithoutExtension(primary.Source);
            var targetFolder = Path.GetDirectoryName(primary.Destination)!;
            var targetStem = Path.GetFileNameWithoutExtension(primary.Destination)!;

            foreach (var extension in MediaTypes.Sidecars)
            {
                // Both conventions are in use: "IMG_1.xmp" and "IMG_1.jpg.xmp".
                foreach (var candidate in new[] { sourceStem + extension, sourceName + extension })
                {
                    if (!sidecars.TryGetValue(Path.Combine(sourceFolder, candidate), out var sidecar) || !_sidecarsTaken.Add(sidecar.Path))
                    {
                        continue;
                    }

                    // Carry over any rename the photo received, so the pair still matches by name.
                    var suffix = Path.GetFileName(sidecar.Path)[sourceStem.Length..];
                    _items.Add(Place(sidecar.Path, sidecar.Size, null, primary.Capture, Path.Combine(targetFolder, targetStem + suffix)));
                }
            }
        }

        private PlanItem Place(string source, long size, MediaKind? kind, Capture? capture, string desired)
        {
            if (FileSystem.SamePath(source, desired))
            {
                return new PlanItem(source, size, kind, capture, PlanAction.InPlace, desired);
            }

            var folder = Path.GetDirectoryName(desired)!;
            var stem = Path.GetFileNameWithoutExtension(desired);
            var extension = Path.GetExtension(desired);
            var candidate = desired;
            for (var attempt = 1; ; attempt++)
            {
                var occupant = Occupant(candidate);
                if (occupant is null)
                {
                    _claimed[candidate] = source;
                    return new PlanItem(source, size, kind, capture, PlanAction.Transfer, candidate, Renamed: attempt > 1);
                }

                // Checked against every taken name, not just the first, so that running the same
                // import twice recognises "name (2).jpg" as the copy it made last time.
                if (FileSystem.HaveSameContent(source, occupant))
                {
                    var action = options.PruneDuplicates && !options.Copy ? PlanAction.PruneDuplicate : PlanAction.SkipDuplicate;
                    return new PlanItem(source, size, kind, capture, action, candidate);
                }

                if (attempt == 1 && options.OnConflict == ConflictPolicy.Skip)
                {
                    return new PlanItem(source, size, kind, capture, PlanAction.SkipExisting, candidate);
                }

                if (attempt == 1 && options.OnConflict == ConflictPolicy.Overwrite)
                {
                    _claimed[candidate] = source;
                    return new PlanItem(source, size, kind, capture, PlanAction.Replace, candidate);
                }

                candidate = Path.Combine(folder, $"{stem} ({attempt + 1}){extension}");
            }
        }

        /// <summary>The file whose content will be at <paramref name="path"/> when this point in the plan is reached.</summary>
        private string? Occupant(string path) =>
            _claimed.TryGetValue(path, out var claimant) ? claimant
            : File.Exists(path) ? path
            : null;
    }
}
