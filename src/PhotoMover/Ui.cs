using System.Reflection;
using Spectre.Console;

namespace PhotoMover;

/// <summary>Console presentation shared by the commands.</summary>
internal static class Ui
{
    /// <summary>How many files a list shows before it is cut short, unless --verbose is given.</summary>
    public const int SampleSize = 10;

    public static void Banner(IAnsiConsole console)
    {
        var version = typeof(Ui).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        // The big lettering is for people; a log file or a pipe gets one plain line.
        if (console.Profile.Capabilities.Interactive && console.Profile.Width >= 64)
        {
            console.Write(new FigletText("photo-mover").Color(Color.DeepPink2));
        }

        console.Write(new Rule($"[bold deeppink2]photo-mover[/] [grey]{version}[/]").LeftJustified().RuleStyle("grey"));
    }

    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    /// <summary>"1 file", "2 files".</summary>
    public static string Count(int count, string noun) => $"{count:N0} {noun}{(count == 1 ? "" : "s")}";

    /// <summary>Writes a titled list, shortened to a sample unless <paramref name="all"/> is set.</summary>
    public static void List<T>(IAnsiConsole console, string title, IReadOnlyCollection<T> items, Func<T, string> markup, bool all)
    {
        if (items.Count == 0)
        {
            return;
        }

        console.WriteLine();
        console.MarkupLine($"{title} [grey]({items.Count:N0})[/]");
        foreach (var item in all ? items : items.Take(SampleSize))
        {
            console.MarkupLine("  " + markup(item));
        }

        if (!all && items.Count > SampleSize)
        {
            console.MarkupLine($"  [grey]… and {items.Count - SampleSize:N0} more. Use --verbose to list them all.[/]");
        }
    }

    public static ProgressColumn[] CountColumns() =>
    [
        new SpinnerColumn(),
        new TaskDescriptionColumn { Alignment = Justify.Left },
        new ProgressBarColumn(),
        new PercentageColumn(),
        new RemainingTimeColumn(),
    ];

    public static ProgressColumn[] ByteColumns() =>
    [
        new SpinnerColumn(),
        new TaskDescriptionColumn { Alignment = Justify.Left },
        new ProgressBarColumn(),
        new PercentageColumn(),
        new DownloadedColumn(),
        new TransferSpeedColumn(),
        new RemainingTimeColumn(),
    ];
}
