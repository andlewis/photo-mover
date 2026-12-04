namespace PhotoMover;

internal enum UndoOutcome
{
    Restored,
    Skipped,
    Failed,
}

internal sealed record UndoResult(JournalEntry Entry, UndoOutcome Outcome, string? Note = null);

/// <summary>
/// Reverses a recorded run, newest change first. It never overwrites a file and never deletes
/// the last copy of one: anything that has changed since the run is skipped and reported.
/// </summary>
internal static class Undo
{
    public static IReadOnlyList<UndoResult> Run(
        JournalHeader header,
        IReadOnlyList<JournalEntry> entries,
        bool dryRun,
        Action<UndoResult>? onItem = null,
        CancellationToken cancellation = default)
    {
        var results = new List<UndoResult>(entries.Count);
        var emptied = new HashSet<string>(FileSystem.PathComparer);
        foreach (var entry in entries.Reverse())
        {
            if (cancellation.IsCancellationRequested)
            {
                break;
            }

            var result = Reverse(entry, dryRun);
            results.Add(result);
            onItem?.Invoke(result);
            if (result.Outcome == UndoOutcome.Restored && entry.Operation != JournalOperation.Prune)
            {
                emptied.Add(Path.GetDirectoryName(entry.Destination)!);
            }
        }

        if (!dryRun)
        {
            foreach (var folder in emptied)
            {
                RemoveEmptyFolders(folder, FileSystem.Normalize(header.Destination));
            }
        }

        return results;
    }

    private static UndoResult Reverse(JournalEntry entry, bool dryRun)
    {
        try
        {
            var destination = new FileInfo(entry.Destination);
            var note = entry.Replaced ? "The file this one replaced could not be brought back." : null;
            switch (entry.Operation)
            {
                case JournalOperation.Move:
                    if (!destination.Exists)
                    {
                        return new UndoResult(entry, UndoOutcome.Skipped, "No longer at the destination.");
                    }

                    if (File.Exists(entry.Source))
                    {
                        return new UndoResult(entry, UndoOutcome.Skipped, "Another file now has its original name.");
                    }

                    if (!dryRun)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(entry.Source)!);
                        destination.MoveTo(entry.Source, overwrite: false);
                    }

                    return new UndoResult(entry, UndoOutcome.Restored, note);

                case JournalOperation.Copy:
                    if (!destination.Exists)
                    {
                        return new UndoResult(entry, UndoOutcome.Skipped, "No longer at the destination.");
                    }

                    if (IsChanged(destination, entry))
                    {
                        return new UndoResult(entry, UndoOutcome.Skipped, "The copy was modified after it was made, so it was kept.");
                    }

                    if (!File.Exists(entry.Source))
                    {
                        return new UndoResult(entry, UndoOutcome.Skipped, "The original is gone, so the copy was kept.");
                    }

                    if (!dryRun)
                    {
                        destination.Delete();
                    }

                    return new UndoResult(entry, UndoOutcome.Restored, note);

                case JournalOperation.Prune:
                    if (File.Exists(entry.Source))
                    {
                        return new UndoResult(entry, UndoOutcome.Skipped, "Another file now has its original name.");
                    }

                    if (!destination.Exists || IsChanged(destination, entry))
                    {
                        return new UndoResult(entry, UndoOutcome.Skipped, "The copy it duplicated is gone or has changed.");
                    }

                    if (!dryRun)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(entry.Source)!);
                        destination.CopyTo(entry.Source, overwrite: false);
                    }

                    return new UndoResult(entry, UndoOutcome.Restored);

                default:
                    return new UndoResult(entry, UndoOutcome.Failed, $"Unknown operation '{entry.Operation}'.");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new UndoResult(entry, UndoOutcome.Failed, e.Message);
        }
    }

    private static bool IsChanged(FileInfo file, JournalEntry entry) =>
        // File systems store times at differing precision; whole seconds are all that can be relied on.
        file.Length != entry.Size || Math.Abs((file.LastWriteTimeUtc - entry.ModifiedUtc).TotalSeconds) > 2;

    /// <summary>Removes the dated folders a run created, once undoing has left them empty.</summary>
    private static void RemoveEmptyFolders(string folder, string root)
    {
        try
        {
            while (FileSystem.IsInside(folder, root)
                   && Directory.Exists(folder)
                   && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
                folder = Path.GetDirectoryName(folder)!;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Tidying up is a courtesy; a folder that will not go is not worth failing the undo for.
        }
    }
}
