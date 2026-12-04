using System.Text.Json;
using Spectre.Console;

namespace PhotoMover;

/// <summary>Reverses an earlier run from its journal and reports it on the console.</summary>
internal sealed class UndoCommand(IAnsiConsole console, string journalDirectory)
{
    public int Run(string? journalPath, bool dryRun, bool verbose, CancellationToken cancellation)
    {
        Ui.Banner(console);

        journalPath ??= Journal.FindLatest(journalDirectory);
        if (journalPath is null)
        {
            console.MarkupLine("There is no run left to undo.");
            return ExitCode.Success;
        }

        JournalHeader header;
        IReadOnlyList<JournalEntry> entries;
        try
        {
            (header, entries) = Journal.Read(journalPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            console.MarkupLine($"[red]Could not read the journal:[/] {e.Message.EscapeMarkup()}");
            return ExitCode.Usage;
        }

        console.MarkupLine(
            $"Undoing the run of [bold]{header.Started.LocalDateTime:f}[/]: {entries.Count:N0} changes " +
            $"from {header.Source.EscapeMarkup()} to {header.Destination.EscapeMarkup()}");
        if (dryRun)
        {
            console.MarkupLine("[black on yellow] DRY RUN [/] [yellow]Nothing will be changed.[/]");
        }

        var results = dryRun || entries.Count == 0
            ? Undo.Run(header, entries, dryRun, cancellation: cancellation)
            : console.Progress().Columns(Ui.CountColumns()).Start(progress =>
            {
                var task = progress.AddTask("Putting files back", maxValue: entries.Count);
                return Undo.Run(header, entries, dryRun, _ => task.Increment(1), cancellation);
            });

        var restored = results.Where(r => r.Outcome == UndoOutcome.Restored).ToList();
        var skipped = results.Where(r => r.Outcome == UndoOutcome.Skipped).ToList();
        var failed = results.Where(r => r.Outcome == UndoOutcome.Failed).ToList();
        var cancelled = results.Count < entries.Count;

        if (dryRun || verbose)
        {
            Ui.List(console, dryRun ? "[bold]Would put back[/]" : "[bold]Put back[/]", restored, r => r.Entry.Source.EscapeMarkup(), verbose);
        }

        Ui.List(console, "[yellow]Put back, with a caveat[/]", restored.Where(r => r.Note is not null).ToList(), Describe, verbose);
        Ui.List(console, "[yellow]Skipped[/]", skipped, Describe, verbose);
        Ui.List(console, "[red]Failed[/]", failed, Describe, verbose);

        console.WriteLine();
        var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey)
            .AddColumn("Result")
            .AddColumn(new TableColumn("Files").RightAligned());
        table.AddRow($"[green]{(dryRun ? "Would put back" : "Put back")}[/]", $"[green]{restored.Count:N0}[/]");
        if (skipped.Count > 0)
        {
            table.AddRow("[yellow]Skipped[/]", $"[yellow]{skipped.Count:N0}[/]");
        }

        if (failed.Count > 0)
        {
            table.AddRow("[red]Failed[/]", $"[red]{failed.Count:N0}[/]");
        }

        if (cancelled)
        {
            table.AddRow("[yellow]Not reached before cancelling[/]", $"[yellow]{entries.Count - results.Count:N0}[/]");
        }

        console.Write(table);

        // A journal with failures stays current, so running undo again retries what is left.
        if (!dryRun && !cancelled && failed.Count == 0)
        {
            Journal.MarkUndone(journalPath);
        }

        return cancelled ? ExitCode.Cancelled
            : failed.Count > 0 ? ExitCode.Failures
            : ExitCode.Success;
    }

    private static string Describe(UndoResult result) =>
        $"{result.Entry.Destination.EscapeMarkup()} [grey]{result.Note.EscapeMarkup()}[/]";
}
