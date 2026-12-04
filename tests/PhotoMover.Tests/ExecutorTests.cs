namespace PhotoMover.Tests;

public sealed class ExecutorTests : IDisposable
{
    private static readonly DateTime Day = new(2020, 7, 4, 10, 0, 0);
    private const string DayFolder = "out/2020/2020_07/2020_07_04/";

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static byte[] Photo(string salt = "") => TestMedia.Jpeg(taken: Day, salt: salt);

    private async Task<(IReadOnlyList<ItemResult> Results, string? Journal)> RunAsync(OrganizeOptions options)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var plan = await Planner.BuildAsync(options, Planner.Scan(options, cancellation: cancellation), cancellation: cancellation);
        using var journal = new JournalWriter(_temp.Journals, new JournalHeader(Journal.Version, DateTimeOffset.Now, options.Source, options.Destination));
        return (Executor.Run(plan, options, options.DryRun ? null : journal, cancellation: cancellation), journal.Path);
    }

    [Fact]
    public async Task Moving_takes_the_file_out_of_the_source()
    {
        _temp.Write("in/sub/a.jpg", Photo());

        var (results, _) = await RunAsync(_temp.Options);

        Assert.Equal(Outcome.Done, Assert.Single(results).Outcome);
        Assert.Equal([DayFolder + "a.jpg"], _temp.Files("in").Concat(_temp.Files("out")));
    }

    [Fact]
    public async Task Copying_leaves_the_source_as_it_was()
    {
        _temp.Write("in/a.jpg", Photo());

        await RunAsync(_temp.Options with { Copy = true });

        Assert.Equal(["in/a.jpg", DayFolder + "a.jpg"], _temp.Files("in").Concat(_temp.Files("out")));
    }

    [Fact]
    public async Task A_dry_run_reports_the_same_plan_but_touches_nothing()
    {
        _temp.Write("in/a.jpg", Photo());
        _temp.Write("in/b.jpg", Photo("b"));

        var (results, journal) = await RunAsync(_temp.Options with { DryRun = true, PruneDuplicates = true });

        Assert.All(results, r => Assert.Equal(Outcome.Done, r.Outcome));
        Assert.Equal(["in/a.jpg", "in/b.jpg"], _temp.Files());
        Assert.Null(journal);
    }

    [Fact]
    public async Task Nothing_is_lost_when_names_clash()
    {
        var existing = Photo("already there");
        var first = Photo("camera one");
        var second = Photo("camera two");
        _temp.Write(DayFolder + "IMG_0001.jpg", existing);
        _temp.Write("in/card1/IMG_0001.jpg", first);
        _temp.Write("in/card2/IMG_0001.jpg", second);

        await RunAsync(_temp.Options);

        Assert.Equal(existing, File.ReadAllBytes(_temp.PathOf(DayFolder + "IMG_0001.jpg")));
        Assert.Equal(first, File.ReadAllBytes(_temp.PathOf(DayFolder + "IMG_0001 (2).jpg")));
        Assert.Equal(second, File.ReadAllBytes(_temp.PathOf(DayFolder + "IMG_0001 (3).jpg")));
        Assert.Empty(_temp.Files("in"));
    }

    [Fact]
    public async Task Overwrite_replaces_the_existing_file_when_asked_to()
    {
        var newcomer = Photo("newcomer");
        _temp.Write(DayFolder + "a.jpg", Photo("already there"));
        _temp.Write("in/a.jpg", newcomer);

        await RunAsync(_temp.Options with { OnConflict = ConflictPolicy.Overwrite });

        Assert.Equal([DayFolder + "a.jpg"], _temp.Files("in").Concat(_temp.Files("out")));
        Assert.Equal(newcomer, File.ReadAllBytes(_temp.PathOf(DayFolder + "a.jpg")));
    }

    [Fact]
    public async Task Duplicates_stay_in_the_source_unless_pruning_is_requested()
    {
        _temp.Write(DayFolder + "a.jpg", Photo());
        _temp.Write("in/a.jpg", Photo());

        var (kept, _) = await RunAsync(_temp.Options);
        Assert.Equal(Outcome.Left, Assert.Single(kept).Outcome);
        Assert.True(_temp.Exists("in/a.jpg"));

        var (pruned, _) = await RunAsync(_temp.Options with { PruneDuplicates = true });
        Assert.Equal(Outcome.Done, Assert.Single(pruned).Outcome);
        Assert.False(_temp.Exists("in/a.jpg"));
        Assert.True(_temp.Exists(DayFolder + "a.jpg"));
    }

    [Fact]
    public async Task Pruning_keeps_the_source_if_the_destination_copy_changed_after_planning()
    {
        var options = _temp.Options with { PruneDuplicates = true };
        var cancellation = TestContext.Current.CancellationToken;
        _temp.Write(DayFolder + "a.jpg", Photo());
        _temp.Write("in/a.jpg", Photo());
        var plan = await Planner.BuildAsync(options, Planner.Scan(options, cancellation: cancellation), cancellation: cancellation);

        _temp.Write(DayFolder + "a.jpg", Photo("edited in the meantime"));
        var result = Assert.Single(Executor.Run(plan, options, journal: null, cancellation: cancellation));

        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.True(_temp.Exists("in/a.jpg"));
    }

    [Fact]
    public async Task One_file_that_cannot_be_moved_does_not_stop_the_rest()
    {
        _temp.Write("in/a.jpg", Photo());
        _temp.Write("in/b.jpg", TestMedia.Jpeg(taken: Day.AddDays(1)));
        _temp.Write("out/2020/2020_07/2020_07_04", [0]); // a file squatting where a's folder should go

        var (results, _) = await RunAsync(_temp.Options);

        Assert.Equal(Outcome.Failed, Assert.Single(results, r => r.Item.Source == _temp.PathOf("in/a.jpg")).Outcome);
        Assert.True(_temp.Exists("in/a.jpg"));
        Assert.True(_temp.Exists("out/2020/2020_07/2020_07_05/b.jpg"));
    }

    [Fact]
    public async Task Cancelling_stops_before_the_next_file()
    {
        _temp.Write("in/a.jpg", Photo());
        _temp.Write("in/b.jpg", Photo("b"));
        var options = _temp.Options;
        var plan = await Planner.BuildAsync(options, Planner.Scan(options, cancellation: TestContext.Current.CancellationToken), cancellation: TestContext.Current.CancellationToken);
        using var cancel = new CancellationTokenSource();

        var results = Executor.Run(plan, options, journal: null, onItem: _ => cancel.Cancel(), cancel.Token);

        Assert.Single(results);
        Assert.Single(_temp.Files("in"));
    }

    [Fact]
    public async Task A_run_that_changes_nothing_leaves_no_journal()
    {
        _temp.Write("in/a.jpg", TestMedia.Jpeg()); // undated, so nothing moves

        var (_, journal) = await RunAsync(_temp.Options);

        Assert.Null(journal);
        Assert.False(Directory.Exists(_temp.Journals));
    }
}
