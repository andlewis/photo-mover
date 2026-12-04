namespace PhotoMover.Tests;

public sealed class MetadataReaderTests : IDisposable
{
    private static readonly DateTime Now = new(2024, 6, 1, 12, 0, 0);
    private static readonly DateTime Taken = new(2020, 7, 4, 21, 30, 15);

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private MediaMetadata Read(string name, byte[] content, bool useFileDate = false) =>
        MetadataReader.Read(_temp.Write("in/" + name, content), useFileDate, Now);

    [Fact]
    public void Date_taken_wins_over_the_date_an_editor_last_saved_the_file()
    {
        var metadata = Read("a.jpg", TestMedia.Jpeg(taken: Taken, digitized: Taken.AddMinutes(1), modified: Taken.AddYears(2)));

        Assert.Equal(new Capture(Taken, DateSource.ExifOriginal), metadata.Capture);
    }

    [Fact]
    public void Falls_back_through_digitised_then_modified_dates()
    {
        Assert.Equal(
            new Capture(Taken.AddMinutes(1), DateSource.ExifDigitized),
            Read("a.jpg", TestMedia.Jpeg(digitized: Taken.AddMinutes(1), modified: Taken.AddYears(2))).Capture);
        Assert.Equal(
            new Capture(Taken.AddYears(2), DateSource.ExifModified),
            Read("b.jpg", TestMedia.Jpeg(modified: Taken.AddYears(2))).Capture);
    }

    [Fact]
    public void Xmp_dates_keep_the_time_as_written_whatever_the_offset()
    {
        var metadata = Read("a.jpg", TestMedia.Jpeg(xmpCreateDate: "2019-03-04T23:30:00+09:00"));

        Assert.Equal(new Capture(new DateTime(2019, 3, 4, 23, 30, 0), DateSource.Xmp), metadata.Capture);
    }

    [Theory]
    [InlineData("qt  ", "clip.mov")]
    [InlineData("isom", "clip.mp4")]
    public void Video_header_time_is_converted_from_utc_to_local(string brand, string name)
    {
        var utc = new DateTime(2020, 7, 5, 3, 30, 0, DateTimeKind.Utc);

        var metadata = Read(name, TestMedia.Movie(utc, brand));

        Assert.Equal(new Capture(DateTime.SpecifyKind(utc.ToLocalTime(), DateTimeKind.Unspecified), DateSource.QuickTimeHeader), metadata.Capture);
    }

    [Fact]
    public void A_camera_with_no_clock_set_does_not_date_the_video_to_1904()
    {
        var unset = TestMedia.Movie(new DateTime(1904, 1, 1));

        Assert.Null(Read("clip.mov", unset).Capture);
        Assert.Equal(
            new Capture(new DateTime(2023, 5, 6, 12, 34, 56), DateSource.FileName),
            Read("VID_20230506_123456.mov", unset).Capture);
    }

    [Fact]
    public void A_date_in_the_future_is_treated_as_corrupt()
    {
        Assert.Null(Read("a.jpg", TestMedia.Jpeg(taken: Now.AddYears(3))).Capture);
    }

    [Fact]
    public void An_unreadable_file_is_dated_by_its_name_instead_of_stopping_the_run()
    {
        var metadata = Read("IMG_20230506_123456.jpg", [1, 2, 3, 4, 5]);

        Assert.Equal(new Capture(new DateTime(2023, 5, 6, 12, 34, 56), DateSource.FileName), metadata.Capture);
    }

    [Fact]
    public void The_file_timestamp_is_used_only_when_asked_for()
    {
        var path = _temp.Write("in/scan.jpg", TestMedia.Jpeg());
        var stamp = new DateTime(2015, 2, 3, 4, 5, 6);
        File.SetCreationTime(path, stamp.AddDays(10));
        File.SetLastWriteTime(path, stamp);

        Assert.Null(MetadataReader.Read(path, useFileDate: false, Now).Capture);
        Assert.Equal(new Capture(stamp, DateSource.FileSystem), MetadataReader.Read(path, useFileDate: true, Now).Capture);
    }

    [Theory]
    [InlineData("Canon", "Canon EOS 5D", "Canon EOS 5D")]
    [InlineData("Apple", "iPhone 12", "Apple iPhone 12")]
    [InlineData("SONY", null, "SONY")]
    [InlineData(null, "Pixel 7", "Pixel 7")]
    [InlineData(null, null, null)]
    public void Camera_is_make_and_model_without_repeating_the_make(string? make, string? model, string? expected)
    {
        Assert.Equal(expected, Read("a.jpg", TestMedia.Jpeg(taken: Taken, make: make, model: model)).Camera);
    }

    [Theory]
    [InlineData("2023-05-06T21:30:00-0600", "2023-05-06 21:30:00")]
    [InlineData("2023-05-06T21:30:00+02:00", "2023-05-06 21:30:00")]
    [InlineData("2023-05-06T21:30:00.50Z", "2023-05-06 21:30:00")]
    [InlineData("2023-05-06T21:30", "2023-05-06 21:30:00")]
    [InlineData("2023-05-06", "2023-05-06 00:00:00")]
    public void Iso_dates_are_read_as_wall_clock_time(string text, string expected)
    {
        Assert.True(MetadataReader.TryParseIsoWallClock(text, out var date));
        Assert.Equal(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), date);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("yesterday")]
    [InlineData("2023-13-06")]
    public void Text_that_is_not_an_iso_date_is_rejected(string? text)
    {
        Assert.False(MetadataReader.TryParseIsoWallClock(text, out _));
    }
}
