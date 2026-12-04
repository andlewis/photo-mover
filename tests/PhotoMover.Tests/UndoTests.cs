namespace PhotoMover.Tests;

public sealed class UndoTests : IDisposable
{
    private static readonly DateTime Day = new(2020, 7, 4, 10, 0, 0);
    private const string DayFolder = "out/2020/2020_07/2020_07_04/";

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static byte[] Photo(string salt = "") => TestMedia.Jpeg(taken: Day, salt: salt);

    private async Task<string> OrganizeAsync(OrganizeOptions options)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var plan = await Planner.BuildAsync(options, Planner.Scan(options, cancellation: cancellation), cancellation: cancellation);
        using var journal = new JournalWriter(_temp.Journals, new JournalHeader(Journal.Version, DateTimeOffset.Now, options.Source, options.Destination));
        Executor.Run(plan, options, journal, cancellation: cancellation);
        return journal.Path!;
    }

    private IReadOnlyList<UndoResult> UndoRun(string journal, bool dryRun = false)
    {
        var (header, entries) = Journal.Read(journal);
        return Undo.Run(header, entries, dryRun, cancellation: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Undoing_a_move_puts_every_file_back_and_removes_the_folders_it_made()
    {
        _temp.Write("in/a.jpg", Photo());
        _temp.Write("in/sub/b.jpg", Photo("b"));
        _temp.Write("in/sub/b.xmp", [1]);
        var before = _temp.Files();

        var results = UndoRun(await OrganizeAsync(_temp.Options));

        Assert.All(results, r => Assert.Equal(UndoOutcome.Restored, r.Outcome));
        Assert.Equal(before, _temp.Files("in"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_temp.Destination));
    }

    [Fact]
    public async Task Undoing_a_copy_removes_the_copies_and_leaves_what_was_already_there()
    {
        _temp.Write("out/2020/keep.jpg", Photo("mine"));
        _temp.Write("in/a.jpg", Photo());

        UndoRun(await OrganizeAsync(_temp.Options with { Copy = true }));

        Assert.Equal(["in/a.jpg", "out/2020/keep.jpg"], _temp.Files("in").Concat(_temp.Files("out")));
    }

    [Fact]
    public async Task A_copy_is_kept_if_it_is_the_only_one_left_or_has_been_edited()
    {
        _temp.Write("in/gone.jpg", Photo("gone"));
        _temp.Write("in/edited.jpg", Photo("edited"));
        var journal = await OrganizeAsync(_temp.Options with { Copy = true });
        File.Delete(_temp.PathOf("in/gone.jpg"));
        _temp.Write(DayFolder + "edited.jpg", Photo("retouched since the copy was made"));

        var results = UndoRun(journal);

        Assert.All(results, r => Assert.Equal(UndoOutcome.Skipped, r.Outcome));
        Assert.Equal([DayFolder + "edited.jpg", DayFolder + "gone.jpg"], _temp.Files("out"));
    }

    [Fact]
    public async Task A_moved_file_is_not_put_back_over_something_that_took_its_place()
    {
        _temp.Write("in/a.jpg", Photo());
        var journal = await OrganizeAsync(_temp.Options);
        var squatter = Photo("new file with the old name");
        _temp.Write("in/a.jpg", squatter);

        var result = Assert.Single(UndoRun(journal));

        Assert.Equal(UndoOutcome.Skipped, result.Outcome);
        Assert.Equal(squatter, File.ReadAllBytes(_temp.PathOf("in/a.jpg")));
        Assert.True(_temp.Exists(DayFolder + "a.jpg"));
    }

    [Fact]
    public async Task Undoing_a_pruned_duplicate_restores_the_source_copy()
    {
        _temp.Write(DayFolder + "a.jpg", Photo());
        _temp.Write("in/a.jpg", Photo());

        UndoRun(await OrganizeAsync(_temp.Options with { PruneDuplicates = true }));

        Assert.Equal(["in/a.jpg", DayFolder + "a.jpg"], _temp.Files("in").Concat(_temp.Files("out")));
    }

    [Fact]
    public async Task A_dry_run_reports_what_would_be_restored_without_doing_it()
    {
        _temp.Write("in/a.jpg", Photo());
        var journal = await OrganizeAsync(_temp.Options);

        var result = Assert.Single(UndoRun(journal, dryRun: true));

        Assert.Equal(UndoOutcome.Restored, result.Outcome);
        Assert.Equal([DayFolder + "a.jpg"], _temp.Files("out"));
    }

    [Fact]
    public async Task Undo_warns_that_an_overwritten_file_cannot_come_back()
    {
        _temp.Write(DayFolder + "a.jpg", Photo("already there"));
        _temp.Write("in/a.jpg", Photo("newcomer"));
        var journal = await OrganizeAsync(_temp.Options with { OnConflict = ConflictPolicy.Overwrite });

        var result = Assert.Single(UndoRun(journal));

        Assert.Equal(UndoOutcome.Restored, result.Outcome);
        Assert.NotNull(result.Note);
        Assert.True(_temp.Exists("in/a.jpg"));
    }

    [Fact]
    public async Task The_latest_journal_is_the_newest_one_not_yet_undone()
    {
        _temp.Write("in/a.jpg", Photo());
        var first = await OrganizeAsync(_temp.Options);
        await Task.Delay(20, TestContext.Current.CancellationToken); // journals are named by start time
        _temp.Write("in/b.jpg", Photo("b"));
        var second = await OrganizeAsync(_temp.Options);

        Assert.Equal(second, Journal.FindLatest(_temp.Journals));
        Journal.MarkUndone(second);
        Assert.Equal(first, Journal.FindLatest(_temp.Journals));
        Journal.MarkUndone(first);
        Assert.Null(Journal.FindLatest(_temp.Journals));
    }

    [Fact]
    public async Task A_journal_cut_off_mid_write_is_still_usable_up_to_the_break()
    {
        _temp.Write("in/a.jpg", Photo());
        var journal = await OrganizeAsync(_temp.Options);
        File.AppendAllText(journal, "{\"operation\":\"Move\",\"sou");

        Assert.Single(Journal.Read(journal).Entries);
    }

    [Fact]
    public void A_file_that_is_not_a_journal_is_rejected()
    {
        var path = _temp.Write("journals/bogus.journal.jsonl", "{\"version\":99}\n"u8.ToArray());

        Assert.Throws<InvalidDataException>(() => Journal.Read(path));
    }
}
