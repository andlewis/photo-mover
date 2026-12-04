using Spectre.Console.Testing;

namespace PhotoMover.Tests;

public sealed class CliTests : IDisposable
{
    private static readonly DateTime Day = new(2020, 7, 4, 10, 0, 0);
    private const string DayFolder = "out/2020/2020_07/2020_07_04/";

    private readonly TempFolder _temp = new();
    private readonly TestConsole _console = new();

    public void Dispose()
    {
        _console.Dispose();
        _temp.Dispose();
    }

    private Task<int> RunAsync(params string[] args) =>
        Cli.RunAsync(args, _console, _temp.Journals, TestContext.Current.CancellationToken);

    private Task<int> OrganizeAsync(params string[] extra) =>
        RunAsync(["--source", _temp.Source, "--dest", _temp.Destination, .. extra]);

    [Fact]
    public async Task Moves_photos_and_then_undoes_it()
    {
        _temp.Write("in/a.jpg", TestMedia.Jpeg(taken: Day));

        Assert.Equal(ExitCode.Success, await OrganizeAsync());
        Assert.Equal([DayFolder + "a.jpg"], _temp.Files("in").Concat(_temp.Files("out")));
        Assert.Contains("Moved", _console.Output);

        Assert.Equal(ExitCode.Success, await RunAsync("undo"));
        Assert.Equal(["in/a.jpg"], _temp.Files("in").Concat(_temp.Files("out")));

        Assert.Equal(ExitCode.Success, await RunAsync("undo"));
        Assert.Contains("no run left to undo", _console.Output);
    }

    [Fact]
    public async Task Dry_run_changes_nothing_and_says_so()
    {
        _temp.Write("in/a.jpg", TestMedia.Jpeg(taken: Day));

        Assert.Equal(ExitCode.Success, await OrganizeAsync("--dry-run"));

        Assert.Equal(["in/a.jpg"], _temp.Files());
        Assert.Contains("Would move", _console.Output);
    }

    [Fact]
    public async Task Options_from_the_first_version_still_work()
    {
        _temp.Write(DayFolder + "a.jpg", TestMedia.Jpeg(taken: Day, salt: "already there"));
        _temp.Write("in/a.jpg", TestMedia.Jpeg(taken: Day, salt: "newcomer"));
        _temp.Write("in/sub/b.jpg", TestMedia.Jpeg(taken: Day));

        Assert.Equal(ExitCode.Success, await OrganizeAsync("--copy", "--overwrite", "--includeSubfolders", "false"));

        Assert.Equal(["in/a.jpg", "in/sub/b.jpg", DayFolder + "a.jpg"], _temp.Files("in").Concat(_temp.Files("out")));
        Assert.Equal(File.ReadAllBytes(_temp.PathOf("in/a.jpg")), File.ReadAllBytes(_temp.PathOf(DayFolder + "a.jpg")));
    }

    [Fact]
    public async Task A_custom_pattern_and_file_dates_can_be_combined()
    {
        var path = _temp.Write("in/scan.png", [1, 2, 3]);
        File.SetCreationTime(path, new DateTime(2015, 2, 3));
        File.SetLastWriteTime(path, new DateTime(2015, 2, 3));

        Assert.Equal(ExitCode.Success, await OrganizeAsync("--pattern", "{kind}/{yyyy}-{MM}", "--use-file-date"));

        Assert.Equal(["out/Photos/2015-02/scan.png"], _temp.Files("in").Concat(_temp.Files("out")));
    }

    [Fact]
    public async Task A_failed_file_makes_the_exit_code_non_zero()
    {
        _temp.Write("in/a.jpg", TestMedia.Jpeg(taken: Day));
        _temp.Write("out/2020", [0]); // a file where the year folder needs to be

        Assert.Equal(ExitCode.Failures, await OrganizeAsync());
        Assert.True(_temp.Exists("in/a.jpg"));
        Assert.Contains("Failed", _console.Output);
    }

    [Theory]
    [InlineData("--pattern", "{bogus}")]
    [InlineData("--pattern", "../{yyyy}")]
    [InlineData("--on-conflict", "explode")]
    public async Task Bad_options_are_refused_before_anything_is_touched(params string[] extra)
    {
        _temp.Write("in/a.jpg", TestMedia.Jpeg(taken: Day));

        Assert.Equal(ExitCode.Usage, await OrganizeAsync(extra));
        Assert.Equal(["in/a.jpg"], _temp.Files());
    }

    [Fact]
    public async Task A_source_folder_that_does_not_exist_is_an_error()
    {
        Assert.Equal(ExitCode.Usage, await RunAsync("--source", _temp.PathOf("nope"), "--dest", _temp.Destination));
    }

    [Fact]
    public async Task Conflict_policies_are_named_in_lower_case()
    {
        _temp.Write(DayFolder + "a.jpg", TestMedia.Jpeg(taken: Day, salt: "already there"));
        _temp.Write("in/a.jpg", TestMedia.Jpeg(taken: Day, salt: "newcomer"));

        Assert.Equal(ExitCode.Success, await OrganizeAsync("--on-conflict", "skip"));

        Assert.Equal(["in/a.jpg", DayFolder + "a.jpg"], _temp.Files("in").Concat(_temp.Files("out")));
    }

    [Fact]
    public async Task Cancelling_before_the_move_starts_leaves_everything_alone()
    {
        _temp.Write("in/a.jpg", TestMedia.Jpeg(taken: Day));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var exitCode = await Cli.RunAsync(["--source", _temp.Source, "--dest", _temp.Destination], _console, _temp.Journals, cancelled.Token);

        Assert.Equal(ExitCode.Cancelled, exitCode);
        Assert.Equal(["in/a.jpg"], _temp.Files());
    }

    [Fact]
    public async Task An_interactive_terminal_gets_the_same_result_with_live_progress()
    {
        using var terminal = new TestConsole().Interactive().EmitAnsiSequences().Width(120);
        _temp.Write("in/a.jpg", TestMedia.Jpeg(taken: Day));

        var exitCode = await Cli.RunAsync(["--source", _temp.Source, "--dest", _temp.Destination], terminal, _temp.Journals, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCode.Success, exitCode);
        Assert.Equal([DayFolder + "a.jpg"], _temp.Files("in").Concat(_temp.Files("out")));
    }

    [Fact]
    public async Task Paths_with_markup_characters_are_printed_literally()
    {
        _temp.Write("in/[2020] trip/a [draft].jpg", TestMedia.Jpeg(taken: Day));
        _temp.Write("in/[2020] trip/undated [x].jpg", TestMedia.Jpeg());

        Assert.Equal(ExitCode.Success, await OrganizeAsync("--dry-run", "--verbose"));

        Assert.Contains("a [draft].jpg", _console.Output);
        Assert.Contains("undated [x].jpg", _console.Output);
    }
}
