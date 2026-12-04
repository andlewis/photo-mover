namespace PhotoMover.Tests;

public sealed class PlannerTests : IDisposable
{
    private static readonly DateTime Day = new(2020, 7, 4, 10, 0, 0);
    private const string DayFolder = "out/2020/2020_07/2020_07_04/";

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private async Task<Plan> PlanAsync(OrganizeOptions? options = null)
    {
        options ??= _temp.Options;
        var cancellation = TestContext.Current.CancellationToken;
        return await Planner.BuildAsync(options, Planner.Scan(options, cancellation: cancellation), cancellation: cancellation);
    }

    private PlanItem ItemFor(Plan plan, string relativeSource) =>
        Assert.Single(plan.Items, i => i.Source == _temp.PathOf(relativeSource));

    private static byte[] Photo(string salt = "", DateTime? taken = null) => TestMedia.Jpeg(taken: taken ?? Day, salt: salt);

    [Fact]
    public async Task Files_a_photo_under_the_day_it_was_taken()
    {
        _temp.Write("in/a.jpg", Photo());

        var item = Assert.Single((await PlanAsync()).Items);

        Assert.Equal(PlanAction.Transfer, item.Action);
        Assert.Equal(_temp.PathOf(DayFolder + "a.jpg"), item.Destination);
        Assert.False(item.Renamed);
    }

    [Fact]
    public async Task A_photo_without_a_date_has_no_destination()
    {
        _temp.Write("in/a.jpg", TestMedia.Jpeg());

        var item = Assert.Single((await PlanAsync()).Items);

        Assert.Equal(PlanAction.Undated, item.Action);
        Assert.Null(item.Destination);
    }

    [Fact]
    public async Task Files_that_are_not_media_are_counted_but_never_planned()
    {
        _temp.Write("in/notes.txt", [1]);
        _temp.Write("in/._a.jpg", Photo()); // macOS resource fork wearing a photo's extension
        _temp.Write("in/orphan.xmp", [1]);

        var scan = Planner.Scan(_temp.Options, cancellation: TestContext.Current.CancellationToken);

        Assert.Empty(scan.Media);
        Assert.Equal(2, scan.OtherFiles);
        Assert.Empty((await PlanAsync()).Items);
    }

    [Fact]
    public async Task Extension_case_does_not_matter()
    {
        _temp.Write("in/A.JPG", Photo());
        _temp.Write("in/b.Jpeg", Photo("b"));

        Assert.All((await PlanAsync()).Items, i => Assert.Equal(PlanAction.Transfer, i.Action));
        Assert.Equal(2, (await PlanAsync()).Items.Count);
    }

    [Fact]
    public async Task Subfolders_are_searched_unless_turned_off()
    {
        _temp.Write("in/a.jpg", Photo());
        _temp.Write("in/deep/er/b.jpg", Photo("b"));

        Assert.Equal(2, (await PlanAsync()).Items.Count);
        Assert.Single((await PlanAsync(_temp.Options with { Recursive = false })).Items);
    }

    [Fact]
    public async Task A_different_photo_with_the_same_name_is_kept_alongside_under_a_new_name()
    {
        _temp.Write(DayFolder + "a.jpg", Photo("already there"));
        _temp.Write("in/a.jpg", Photo("newcomer"));

        var item = Assert.Single((await PlanAsync()).Items);

        Assert.Equal(PlanAction.Transfer, item.Action);
        Assert.Equal(_temp.PathOf(DayFolder + "a (2).jpg"), item.Destination);
        Assert.True(item.Renamed);
    }

    [Fact]
    public async Task Two_sources_with_one_name_do_not_collide_within_a_single_run()
    {
        _temp.Write("in/card1/IMG_0001.jpg", Photo("camera one"));
        _temp.Write("in/card2/IMG_0001.jpg", Photo("camera two"));

        var plan = await PlanAsync();

        Assert.Equal(_temp.PathOf(DayFolder + "IMG_0001.jpg"), ItemFor(plan, "in/card1/IMG_0001.jpg").Destination);
        Assert.Equal(_temp.PathOf(DayFolder + "IMG_0001 (2).jpg"), ItemFor(plan, "in/card2/IMG_0001.jpg").Destination);
    }

    [Fact]
    public async Task The_same_photo_twice_in_the_source_is_only_filed_once()
    {
        _temp.Write("in/card/a.jpg", Photo());
        _temp.Write("in/card backup/a.jpg", Photo());

        var plan = await PlanAsync();

        Assert.Equal(PlanAction.Transfer, ItemFor(plan, "in/card backup/a.jpg").Action);
        Assert.Equal(PlanAction.SkipDuplicate, ItemFor(plan, "in/card/a.jpg").Action);
    }

    [Theory]
    [InlineData(false, false, PlanAction.SkipDuplicate)]
    [InlineData(true, false, PlanAction.PruneDuplicate)]
    [InlineData(true, true, PlanAction.SkipDuplicate)] // copying never deletes from the source
    public async Task An_exact_copy_already_at_the_destination_is_a_duplicate(bool prune, bool copy, PlanAction expected)
    {
        _temp.Write(DayFolder + "a.jpg", Photo());
        _temp.Write("in/a.jpg", Photo());

        var item = Assert.Single((await PlanAsync(_temp.Options with { PruneDuplicates = prune, Copy = copy })).Items);

        Assert.Equal(expected, item.Action);
        Assert.Equal(_temp.PathOf(DayFolder + "a.jpg"), item.Destination);
    }

    [Fact]
    public async Task Importing_the_same_card_twice_recognises_the_renamed_copy_from_last_time()
    {
        _temp.Write(DayFolder + "a.jpg", Photo("someone else's a.jpg"));
        _temp.Write(DayFolder + "a (2).jpg", Photo("mine"));
        _temp.Write("in/a.jpg", Photo("mine"));

        var item = Assert.Single((await PlanAsync()).Items);

        Assert.Equal(PlanAction.SkipDuplicate, item.Action);
        Assert.Equal(_temp.PathOf(DayFolder + "a (2).jpg"), item.Destination);
    }

    [Theory]
    [InlineData(ConflictPolicy.Skip, PlanAction.SkipExisting)]
    [InlineData(ConflictPolicy.Overwrite, PlanAction.Replace)]
    public async Task The_conflict_policy_decides_what_happens_to_a_different_photo_with_the_same_name(ConflictPolicy policy, PlanAction expected)
    {
        _temp.Write(DayFolder + "a.jpg", Photo("already there"));
        _temp.Write("in/a.jpg", Photo("newcomer"));

        var item = Assert.Single((await PlanAsync(_temp.Options with { OnConflict = policy })).Items);

        Assert.Equal(expected, item.Action);
        Assert.Equal(_temp.PathOf(DayFolder + "a.jpg"), item.Destination);
    }

    [Fact]
    public async Task Sorting_into_a_subfolder_of_the_source_leaves_the_sorted_photos_alone()
    {
        var options = _temp.Options with { Destination = Path.Combine(_temp.Source, "Sorted") };
        _temp.Write("in/a.jpg", Photo());
        _temp.Write("in/Sorted/somewhere/b.jpg", Photo("b"));

        var item = Assert.Single((await PlanAsync(options)).Items);

        Assert.Equal(_temp.PathOf("in/a.jpg"), item.Source);
    }

    [Fact]
    public async Task Reorganising_in_place_only_moves_what_is_misfiled()
    {
        var options = _temp.Options with { Destination = _temp.Source };
        _temp.Write("in/2020/2020_07/2020_07_04/a.jpg", Photo());
        _temp.Write("in/loose/b.jpg", Photo("b"));

        var plan = await PlanAsync(options);

        Assert.Equal(PlanAction.InPlace, ItemFor(plan, "in/2020/2020_07/2020_07_04/a.jpg").Action);
        Assert.Equal(_temp.PathOf("in/2020/2020_07/2020_07_04/b.jpg"), ItemFor(plan, "in/loose/b.jpg").Destination);
    }

    [Fact]
    public async Task Sidecars_travel_with_their_photo_and_take_on_its_new_name()
    {
        _temp.Write(DayFolder + "IMG_1.jpg", Photo("already there"));
        _temp.Write("in/IMG_1.jpg", Photo("newcomer"));
        _temp.Write("in/IMG_1.AAE", [1]);
        _temp.Write("in/IMG_1.jpg.xmp", [2]);
        _temp.Write("in/IMG_2.xmp", [3]); // belongs to nothing

        var plan = await PlanAsync();

        Assert.Equal(3, plan.Items.Count);
        Assert.Equal(_temp.PathOf(DayFolder + "IMG_1 (2).jpg"), ItemFor(plan, "in/IMG_1.jpg").Destination);
        Assert.Equal(_temp.PathOf(DayFolder + "IMG_1 (2).AAE"), ItemFor(plan, "in/IMG_1.AAE").Destination);
        Assert.Equal(_temp.PathOf(DayFolder + "IMG_1 (2).jpg.xmp"), ItemFor(plan, "in/IMG_1.jpg.xmp").Destination);
        Assert.True(ItemFor(plan, "in/IMG_1.AAE").IsSidecar);
    }

    [Fact]
    public async Task Sidecars_stay_behind_with_a_photo_that_is_not_moved()
    {
        _temp.Write("in/a.jpg", TestMedia.Jpeg());
        _temp.Write("in/a.xmp", [1]);

        Assert.Equal(PlanAction.Undated, Assert.Single((await PlanAsync()).Items).Action);
    }

    [Fact]
    public async Task The_pattern_can_use_the_camera()
    {
        var options = _temp.Options with { Pattern = FolderPattern.Parse("{camera}/{yyyy}") };
        _temp.Write("in/a.jpg", TestMedia.Jpeg(taken: Day, make: "Canon", model: "Canon EOS 5D"));

        var item = Assert.Single((await PlanAsync(options)).Items);

        Assert.Equal(_temp.PathOf("out/Canon EOS 5D/2020/a.jpg"), item.Destination);
    }
}
