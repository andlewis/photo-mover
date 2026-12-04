using System.CommandLine;
using Spectre.Console;

namespace PhotoMover;

internal static class ExitCode
{
    public const int Success = 0;
    public const int Failures = 1;
    public const int Usage = 2;
    public const int Cancelled = 130;
}

/// <summary>The command line: what the options are called and how they map onto the engine.</summary>
internal static class Cli
{
    public static async Task<int> RunAsync(string[] args, IAnsiConsole console, string journalDirectory, CancellationToken cancellation)
    {
        if (args.Length == 0)
        {
            args = ["--help"];
        }

        var parsed = Build(console, journalDirectory).Parse(args);

        // Ctrl+C is handled by the caller so that a file in flight is always finished.
        var invocation = new InvocationConfiguration
        {
            ProcessTerminationTimeout = null,

            // The built-in handler reports cancellation as a crash, stack trace and all.
            EnableDefaultExceptionHandler = false,
            Output = console.Profile.Out.Writer,
        };
        try
        {
            var exitCode = await parsed.InvokeAsync(invocation, cancellation);

            // The parser reports its own errors with 1, which would be indistinguishable from "some files failed".
            return parsed.Errors.Count > 0 ? ExitCode.Usage : exitCode;
        }
        catch (OperationCanceledException)
        {
            console.MarkupLine("[yellow]Cancelled before anything was changed.[/]");
            return ExitCode.Cancelled;
        }
    }

    private static RootCommand Build(IAnsiConsole console, string journalDirectory)
    {
        var source = new Option<DirectoryInfo>("--source", "-s")
        {
            Description = "Folder to take photos and videos from.",
            Required = true,
        }.AcceptExistingOnly();

        var destination = new Option<DirectoryInfo>("--dest", "-d")
        {
            Description = "Folder to sort them into. May be the source itself, to reorganise in place.",
            Required = true,
        }.AcceptExistingOnly();

        var copy = new Option<bool>("--copy", "-c")
        {
            Description = "Copy instead of move, leaving the source untouched.",
        };

        var dryRun = new Option<bool>("--dry-run", "-n")
        {
            Description = "Show what would happen without changing anything.",
        };

        var pattern = new Option<string>("--pattern", "-p")
        {
            Description = "Destination folder layout. Braces hold {camera}, {kind} or a date format such as {yyyy}, {MM}, {dd}, {MMMM}.",
            DefaultValueFactory = _ => FolderPattern.Default,
        };
        pattern.Validators.Add(result =>
        {
            if (!FolderPattern.TryParse(result.GetValueOrDefault<string>() ?? "", out _, out var error))
            {
                result.AddError($"--pattern: {error}");
            }
        });

        var onConflict = new Option<ConflictPolicy>("--on-conflict")
        {
            Description = "When a different file already has the name: rename the newcomer to 'name (2)', skip it, or overwrite the existing file.",
            DefaultValueFactory = _ => ConflictPolicy.Rename,
            HelpName = "rename|skip|overwrite",
        };

        var overwrite = new Option<bool>("--overwrite")
        {
            Description = "Same as --on-conflict overwrite.",
        };

        var pruneDuplicates = new Option<bool>("--prune-duplicates")
        {
            Description = "When moving, delete a source file whose exact copy is already at the destination. Without this, such files are left in the source.",
        };

        var useFileDate = new Option<bool>("--use-file-date")
        {
            Description = "For files with no date in their metadata or name, fall back to the file's own timestamp.",
        };

        var recursive = new Option<bool>("--recursive", "-r", "--includeSubfolders")
        {
            Description = "Look in subfolders of the source. Pass 'false' for the top folder only.",
            DefaultValueFactory = _ => true,
        };

        var verbose = new Option<bool>("--verbose", "-v")
        {
            Description = "List every file instead of a sample.",
        };

        var root = new RootCommand("Sorts photos and videos into dated folders using the date they were taken.")
        {
            source, destination, copy, dryRun, pattern, onConflict, overwrite, pruneDuplicates, useFileDate, recursive, verbose,
        };

        root.SetAction((parse, cancellation) =>
        {
            var options = new OrganizeOptions(
                FileSystem.Normalize(parse.GetRequiredValue(source).FullName),
                FileSystem.Normalize(parse.GetRequiredValue(destination).FullName),
                FolderPattern.Parse(parse.GetRequiredValue(pattern)))
            {
                Copy = parse.GetValue(copy),
                DryRun = parse.GetValue(dryRun),
                OnConflict = parse.GetValue(overwrite) ? ConflictPolicy.Overwrite : parse.GetValue(onConflict),
                PruneDuplicates = parse.GetValue(pruneDuplicates),
                UseFileDate = parse.GetValue(useFileDate),
                Recursive = parse.GetValue(recursive),
            };

            return new OrganizeCommand(console, journalDirectory).RunAsync(options, parse.GetValue(verbose), cancellation);
        });

        root.Add(BuildUndo(console, journalDirectory));
        return root;
    }

    private static Command BuildUndo(IAnsiConsole console, string journalDirectory)
    {
        var journal = new Argument<FileInfo?>("journal")
        {
            Description = "Journal of the run to reverse. Defaults to the most recent run not yet undone.",
            Arity = ArgumentArity.ZeroOrOne,
        };

        var dryRun = new Option<bool>("--dry-run", "-n")
        {
            Description = "Show what would be put back without changing anything.",
        };

        var verbose = new Option<bool>("--verbose", "-v")
        {
            Description = "List every file instead of a sample.",
        };

        var undo = new Command("undo", "Puts back the files moved or copied by an earlier run.") { journal, dryRun, verbose };
        undo.SetAction((parse, cancellation) => Task.FromResult(
            new UndoCommand(console, journalDirectory).Run(
                parse.GetValue(journal)?.FullName,
                parse.GetValue(dryRun),
                parse.GetValue(verbose),
                cancellation)));
        return undo;
    }
}
