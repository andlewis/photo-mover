namespace PhotoMover.Tests;

public class FolderPatternTests
{
    private static readonly DateTime Date = new(2023, 5, 6, 21, 30, 0);

    private static string Format(string pattern, MediaKind kind = MediaKind.Photo, string? camera = null) =>
        FolderPattern.Parse(pattern).Format(Date, kind, camera).Replace(Path.DirectorySeparatorChar, '/');

    [Fact]
    public void Default_pattern_is_year_then_month_then_day()
    {
        Assert.Equal("2023/2023_05/2023_05_06", Format(FolderPattern.Default));
    }

    [Theory]
    [InlineData("{yyyy}/{MM}", "2023/05")]
    [InlineData("{yyyy}\\{MM}", "2023/05")]
    [InlineData("{yyyy-MM-dd}", "2023-05-06")]
    [InlineData("{yyyy}/{MM} {MMMM}", "2023/05 May")]
    [InlineData("Archive/{yyyy}", "Archive/2023")]
    [InlineData("{yyyy}/day {d}", "2023/day 6")] // a lone letter is still a date part, not a whole short date
    public void Braces_hold_date_formats(string pattern, string expected)
    {
        Assert.Equal(expected, Format(pattern));
    }

    [Fact]
    public void Kind_separates_photos_from_videos()
    {
        Assert.Equal("Photos/2023", Format("{kind}/{yyyy}", MediaKind.Photo));
        Assert.Equal("Videos/2023", Format("{kind}/{yyyy}", MediaKind.Video));
    }

    [Theory]
    [InlineData("Canon EOS 5D", "Canon EOS 5D")]
    [InlineData(null, "Unknown camera")]
    [InlineData("  ", "Unknown camera")]
    [InlineData("A/B:C", "A_B_C")] // a camera name must not create folders or break the path
    [InlineData("..", "Unknown camera")]
    [InlineData("Trailing dot.", "Trailing dot")]
    public void Camera_names_become_safe_folder_names(string? camera, string expected)
    {
        Assert.Equal(expected, Format("{camera}", camera: camera));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/{yyyy}")]
    [InlineData("C:\\Photos\\{yyyy}")]
    [InlineData("{yyyy}/../{MM}")]
    [InlineData("{yyyy}//{MM}")]
    [InlineData("{yyyy")]
    [InlineData("yyyy}")]
    [InlineData("{nonsense}")]
    [InlineData("{yyyy}/what?")]
    [InlineData("{yyyy}/ends with dot.")]
    public void Rejects_patterns_that_could_not_be_a_folder_below_the_destination(string pattern)
    {
        Assert.False(FolderPattern.TryParse(pattern, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }
}
