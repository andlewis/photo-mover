namespace PhotoMover.Tests;

public class FileNameDateTests
{
    [Theory]
    [InlineData("IMG_20230506_123456.jpg", "2023-05-06 12:34:56")]
    [InlineData("PXL_20230506_123456789.jpg", "2023-05-06 12:34:56")]
    [InlineData("VID_20230506_123456.mp4", "2023-05-06 12:34:56")]
    [InlineData("20230506_123456789_iOS.jpg", "2023-05-06 12:34:56")]
    [InlineData("2023-05-06 12.34.56.jpg", "2023-05-06 12:34:56")]
    [InlineData("Screenshot 2023-05-06 123456.png", "2023-05-06 12:34:56")]
    [InlineData("Screenshot_20230506-123456.png", "2023-05-06 12:34:56")]
    [InlineData("Screenshot 2023-05-06 at 12.34.56.png", "2023-05-06 12:34:56")]
    [InlineData("signal-2023-05-06-123456.jpg", "2023-05-06 12:34:56")]
    [InlineData("IMG-20230506-WA0001.jpg", "2023-05-06 00:00:00")]
    [InlineData("holiday 2023.05.06.jpg", "2023-05-06 00:00:00")]
    public void Reads_the_timestamp_from_common_naming_schemes(string name, string expected)
    {
        Assert.True(FileNameDate.TryParse(name, out var date));
        Assert.Equal(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), date);
    }

    [Theory]
    [InlineData("IMG_0001.jpg")]
    [InlineData("DSC01234.jpg")]
    [InlineData("1683376496123.jpg")] // Unix milliseconds
    [InlineData("120230506.jpg")] // a date glued to a leading digit
    [InlineData("2023050612.jpg")] // a date glued to trailing digits that are not a time
    [InlineData("20231345_120000.jpg")] // month 13
    [InlineData("20230230.jpg")] // 30 February
    [InlineData("2023-05_06.jpg")] // mixed separators
    public void Does_not_invent_a_date_from_other_numbers(string name)
    {
        Assert.False(FileNameDate.TryParse(name, out _));
    }

    [Fact]
    public void Ignores_the_folders_above_the_file()
    {
        Assert.False(FileNameDate.TryParse(Path.Combine("2023-05-06", "IMG_0001.jpg"), out _));
    }
}
