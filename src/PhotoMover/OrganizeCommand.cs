using Spectre.Console;

namespace PhotoMover;

/// <summary>Runs a sort from scan to summary and reports it on the console.</summary>
internal sealed class OrganizeCommand(IAnsiConsole console, string journalDirectory)
{
    public async Task<int> RunAsync(OrganizeOptions options, bool verbose, CancellationToken cancellation)
    {
        Ui.Banner(console);
        WriteSettings(options);

        var scan = console.Status().Start("Scanning…", status => Planner.Scan(
            options,
            found =>
            {
                if (found % 250 == 0)
                {
                    status.Status($"Scanning… {found:N0} found");
                }
            },
            cancellation));

        console.MarkupLine(
            $"Found [bold]{Ui.Count(scan.Media.Count, "media file")}[/] ({Ui.Bytes(scan.MediaBytes)})" +
            $"[grey], {Ui.Count(scan.Sidecars.Count, "sidecar file")}, {Ui.Count(scan.OtherFiles, "other file")} ignored[/]");
        if (scan.Media.Count == 0)
        {
            return ExitCode.Success;
        }

        var plan = await console.Progress().Columns(Ui.CountColumns()).StartAsync(async progress =>
        {
            // Placing is usually instant, but telling a duplicate from a name clash means reading both files.
            var reading = progress.AddTask("Reading capture dates", maxValue: scan.Media.Count);
            var placing = progress.AddTask("Checking the destination", maxValue: scan.Media.Count);
            return await Planner.BuildAsync(options, scan, () => reading.Increment(1), () => placing.Increment(1), cancellation);
        });

        using var journal = options.DryRun
            ? null
            : new JournalWriter(journalDirectory, new JournalHeader(Journal.Version, DateTimeOffset.Now, options.Source, options.Destination));

        var results = Execute(plan, options, journal, cancellation);
        var cancelled = results.Count < plan.Items.Count;

        Report(options, plan, results, verbose);
        if (journal?.Path is { } journalPath)
        {
            console.WriteLine();
            console.MarkupLine($"Changed your mind? [bold]photo-mover undo[/] puts everything back. [grey]Journal: {journalPath.EscapeMarkup()}[/]");
        }

        return cancelled ? ExitCode.Cancelled
            : results.Any(r => r.Outcome == Outcome.Failed) ? ExitCode.Failures
            : ExitCode.Success;
    }

    private IReadOnlyList<ItemResult> Execute(Plan plan, OrganizeOptions options, JournalWriter? journal, CancellationToken cancellation)
    {
        var bytesToTransfer = plan.Items.Where(i => i.Action is PlanAction.Transfer or PlanAction.Replace).Sum(i => i.Size);
        if (options.DryRun || bytesToTransfer == 0)
        {
            return Executor.Run(plan, options, journal, cancellation: cancellation);
        }

        return console.Progress().Columns(Ui.ByteColumns()).Start(progress =>
        {
            var task = progress.AddTask(options.Copy ? "Copying" : "Moving", maxValue: bytesToTransfer);
            return Executor.Run(
                plan,
                options,
                journal,
                result =>
                {
                    if (result.Item.Action is PlanAction.Transfer or PlanAction.Replace)
                    {
                        task.Increment(result.Item.Size);
                    }
                },
                cancellation);
        });
    }

    private void WriteSettings(OrganizeOptions options)
    {
        var settings = new Grid().AddColumn(new GridColumn().PadRight(3)).AddColumn();
        settings.AddRow("[grey]From[/]", options.Source.EscapeMarkup());
        settings.AddRow("[grey]To[/]", Path.Combine(options.Destination, options.Pattern.Text.Replace('/', Path.DirectorySeparatorChar)).EscapeMarkup());
        settings.AddRow("[grey]Mode[/]", (options.Copy ? "Copy" : "Move") + (options.Recursive ? ", including subfolders" : ", top folder only"));
        settings.AddRow("[grey]Name clash[/]", options.OnConflict switch
        {
            ConflictPolicy.Rename => "Keep both, renaming the newcomer",
            ConflictPolicy.Skip => "Leave the newcomer in the source",
            _ => "[red]Overwrite the existing file[/]",
        });
        console.Write(settings);

        if (options.DryRun)
        {
            console.MarkupLine("[black on yellow] DRY RUN [/] [yellow]Nothing will be changed.[/]");
        }

        console.WriteLine();
    }

    private void Report(OrganizeOptions options, Plan plan, IReadOnlyList<ItemResult> results, bool verbose)
    {
        var done = results.Where(r => r.Outcome == Outcome.Done).Select(r => r.Item).ToList();
        var transferred = done.Where(i => i.Action is PlanAction.Transfer or PlanAction.Replace).ToList();
        var verb = (options.DryRun, options.Copy) switch
        {
            (false, false) => "Moved",
            (false, true) => "Copied",
            (true, false) => "Would move",
            (true, true) => "Would copy",
        };

        if (options.DryRun || verbose)
        {
            Ui.List(console, $"[bold]{verb}[/]", transferred, i => DescribeTransfer(options, i), verbose);
        }

        var undated = plan.Items.Where(i => i.Action == PlanAction.Undated).ToList();
        Ui.List(console, "[yellow]No capture date found[/]", undated, i => Relative(options.Source, i.Source), verbose);

        var failed = results.Where(r => r.Outcome == Outcome.Failed).ToList();
        Ui.List(
            console,
            "[red]Failed[/]",
            failed,
            r => $"{Relative(options.Source, r.Item.Source)} [red]{r.Error.EscapeMarkup()}[/]",
            verbose);

        console.WriteLine();
        console.Write(SummaryTable(options, plan, results, transferred, verb));

        var media = transferred.Where(i => !i.IsSidecar).ToList();
        if (media.Count > 0)
        {
            WriteCharts(media);
        }

        if (undated.Count > 0 && !options.UseFileDate)
        {
            console.MarkupLine("[grey]Files with no date stayed where they were. --use-file-date files them by their file timestamp instead.[/]");
        }

        if (!options.Copy && !options.PruneDuplicates && plan.Items.Any(i => i.Action == PlanAction.SkipDuplicate))
        {
            console.MarkupLine("[grey]Duplicates stayed in the source. --prune-duplicates removes them once the destination copy is verified identical.[/]");
        }
    }

    private Table SummaryTable(
        OrganizeOptions options,
        Plan plan,
        IReadOnlyList<ItemResult> results,
        List<PlanItem> transferred,
        string verb)
    {
        var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey)
            .AddColumn("Result")
            .AddColumn(new TableColumn("Files").RightAligned())
            .AddColumn(new TableColumn("Size").RightAligned());

        void Row(string label, IReadOnlyCollection<PlanItem> items, string colour = "default")
        {
            if (items.Count > 0)
            {
                table.AddRow($"[{colour}]{label}[/]", $"[{colour}]{items.Count:N0}[/]", $"[{colour}]{Ui.Bytes(items.Sum(i => i.Size))}[/]");
            }
        }

        List<PlanItem> Planned(PlanAction action) => plan.Items.Where(i => i.Action == action).ToList();
        var pruned = results.Where(r => r is { Outcome: Outcome.Done, Item.Action: PlanAction.PruneDuplicate }).Select(r => r.Item).ToList();

        Row(verb, transferred, "green");
        Row("  of which renamed to avoid a name clash", transferred.Where(i => i.Renamed).ToList(), "grey");
        Row("  of which replaced an existing file", transferred.Where(i => i.Action == PlanAction.Replace).ToList(), "red");
        Row("  of which sidecar files", transferred.Where(i => i.IsSidecar).ToList(), "grey");
        Row(options.DryRun ? "Duplicates that would be removed from the source" : "Duplicates removed from the source", pruned);
        Row("Already at the destination, left in the source", Planned(PlanAction.SkipDuplicate));
        Row("Name already taken, left in the source", Planned(PlanAction.SkipExisting), "yellow");
        Row("Already in the right place", Planned(PlanAction.InPlace));
        Row("No capture date found", Planned(PlanAction.Undated), "yellow");
        Row("Failed", results.Where(r => r.Outcome == Outcome.Failed).Select(r => r.Item).ToList(), "red");
        Row("Not reached before cancelling", plan.Items.Skip(results.Count).ToList(), "yellow");

        if (table.Rows.Count == 0)
        {
            table.AddRow("Nothing to do", "0", "");
        }

        return table;
    }

    private void WriteCharts(List<PlanItem> media)
    {
        var byYear = new BarChart().Label("[bold]By year taken[/]").LeftAlignLabel().Width(Math.Min(console.Profile.Width, 72));
        foreach (var year in media.GroupBy(i => i.Capture!.Value.Date.Year).OrderBy(g => g.Key))
        {
            byYear.AddItem(year.Key.ToString(), year.Count(), Color.DeepPink2);
        }

        console.Write(byYear);
        console.WriteLine();

        Color[] palette = [Color.Green, Color.DarkSeaGreen, Color.DeepSkyBlue1, Color.MediumPurple, Color.SteelBlue, Color.Orange1, Color.Yellow, Color.Red];
        var bySource = new BreakdownChart().Width(Math.Min(console.Profile.Width, 72));
        foreach (var source in media.GroupBy(i => i.Capture!.Value.Source).OrderBy(g => g.Key))
        {
            bySource.AddItem(Describe(source.Key), source.Count(), palette[(int)source.Key]);
        }

        console.MarkupLine("[bold]Where the dates came from[/]");
        console.Write(bySource);
    }

    private static string DescribeTransfer(OrganizeOptions options, PlanItem item)
    {
        var note = item switch
        {
            { Action: PlanAction.Replace } => " [red](replaces existing)[/]",
            { Renamed: true } => " [grey](renamed)[/]",
            _ => "",
        };
        var date = item.IsSidecar ? "[grey]         sidecar[/]" : $"[grey]{item.Capture!.Value.Date:yyyy-MM-dd HH:mm}[/]";
        return $"{date}  {Relative(options.Source, item.Source)} [grey]→[/] {Relative(options.Destination, item.Destination!)}{note}";
    }

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).EscapeMarkup();

    private static string Describe(DateSource source) => source switch
    {
        DateSource.ExifOriginal => "EXIF date taken",
        DateSource.ExifDigitized => "EXIF date digitised",
        DateSource.QuickTimeCreationDate => "Video creation date",
        DateSource.Xmp => "XMP",
        DateSource.QuickTimeHeader => "Video header",
        DateSource.ExifModified => "EXIF date modified",
        DateSource.FileName => "File name",
        _ => "File timestamp",
    };
}
