namespace PhotoMover;

internal enum Outcome
{
    Done,

    /// <summary>The plan called for leaving this file alone.</summary>
    Left,
    Failed,
}

internal sealed record ItemResult(PlanItem Item, Outcome Outcome, string? Error = null);

/// <summary>Carries out a plan. Every decision was made by the <see cref="Planner"/>; this only acts.</summary>
internal static class Executor
{
    /// <returns>One result per item reached. Fewer than the plan holds means the run was cancelled.</returns>
    public static IReadOnlyList<ItemResult> Run(
        Plan plan,
        OrganizeOptions options,
        JournalWriter? journal,
        Action<ItemResult>? onItem = null,
        CancellationToken cancellation = default)
    {
        var results = new List<ItemResult>(plan.Items.Count);
        foreach (var item in plan.Items)
        {
            if (cancellation.IsCancellationRequested)
            {
                break;
            }

            var result = Apply(item, options, journal);
            results.Add(result);
            onItem?.Invoke(result);
        }

        return results;
    }

    private static ItemResult Apply(PlanItem item, OrganizeOptions options, JournalWriter? journal)
    {
        try
        {
            switch (item.Action)
            {
                case PlanAction.Transfer or PlanAction.Replace:
                    if (!options.DryRun)
                    {
                        Transfer(item, options.Copy, journal);
                    }

                    return new ItemResult(item, Outcome.Done);

                case PlanAction.PruneDuplicate:
                    if (options.DryRun)
                    {
                        return new ItemResult(item, Outcome.Done);
                    }

                    // The one place a file is deleted without a copy being made first, so the
                    // plan's judgement is checked again against what is on disk right now.
                    if (!FileSystem.HaveSameContent(item.Source, item.Destination!))
                    {
                        return new ItemResult(item, Outcome.Failed, "The copy at the destination is missing or no longer identical, so the source was kept.");
                    }

                    var kept = new FileInfo(item.Destination!);
                    File.Delete(item.Source);
                    journal?.Record(new JournalEntry(JournalOperation.Prune, item.Source, item.Destination!, kept.Length, kept.LastWriteTimeUtc));
                    return new ItemResult(item, Outcome.Done);

                default:
                    return new ItemResult(item, Outcome.Left);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new ItemResult(item, Outcome.Failed, e.Message);
        }
    }

    private static void Transfer(PlanItem item, bool copy, JournalWriter? journal)
    {
        var destination = item.Destination!;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        // Anything other than a planned replacement refuses to overwrite: if a file appeared
        // at the destination since planning, failing is better than destroying it.
        var replace = item.Action == PlanAction.Replace;
        var replaced = replace && File.Exists(destination);
        if (copy)
        {
            File.Copy(item.Source, destination, replace);
        }
        else
        {
            File.Move(item.Source, destination, replace);
        }

        var written = new FileInfo(destination);
        journal?.Record(new JournalEntry(
            copy ? JournalOperation.Copy : JournalOperation.Move,
            item.Source,
            destination,
            written.Length,
            written.LastWriteTimeUtc,
            replaced));
    }
}
