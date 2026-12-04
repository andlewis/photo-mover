using System.Text.RegularExpressions;

namespace PhotoMover;

/// <summary>
/// Recovers a timestamp from the file names cameras, phones and chat apps generate, such as
/// <c>IMG_20230506_123456.jpg</c>, <c>20230506_123456789_iOS.jpg</c>, <c>2023-05-06 12.34.56.jpg</c>,
/// <c>Screenshot 2023-05-06 123456.png</c> and <c>IMG-20230506-WA0001.jpg</c>.
/// </summary>
internal static partial class FileNameDate
{
    // A date must not be glued to other digits, so counters and Unix timestamps are not misread.
    // The time is optional; when present it may be followed by more digits (milliseconds).
    [GeneratedRegex(
        @"(?<!\d)(?<y>(?:19|20)\d{2})(?<sep>[-_.]?)(?<mo>0[1-9]|1[0-2])\k<sep>(?<d>0[1-9]|[12]\d|3[01])" +
        @"(?:(?:\ at\ |[-_.\ T])?(?<h>[01]\d|2[0-3])[-_.:]?(?<mi>[0-5]\d)[-_.:]?(?<s>[0-5]\d)|(?!\d))",
        RegexOptions.CultureInvariant)]
    private static partial Regex Timestamp();

    public static bool TryParse(string fileName, out DateTime date)
    {
        foreach (Match match in Timestamp().Matches(Path.GetFileNameWithoutExtension(fileName)))
        {
            var year = int.Parse(match.Groups["y"].ValueSpan);
            var month = int.Parse(match.Groups["mo"].ValueSpan);
            var day = int.Parse(match.Groups["d"].ValueSpan);
            if (day > DateTime.DaysInMonth(year, month))
            {
                continue;
            }

            date = new DateTime(year, month, day);
            if (match.Groups["h"].Success)
            {
                date = date
                    .AddHours(int.Parse(match.Groups["h"].ValueSpan))
                    .AddMinutes(int.Parse(match.Groups["mi"].ValueSpan))
                    .AddSeconds(int.Parse(match.Groups["s"].ValueSpan));
            }

            return true;
        }

        date = default;
        return false;
    }
}
