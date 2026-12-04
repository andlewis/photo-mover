using System.Globalization;
using System.Text;

namespace PhotoMover;

/// <summary>
/// The destination folder layout, written as a template such as
/// <c>{yyyy}/{yyyy}_{MM}/{yyyy}_{MM}_{dd}</c>. Text in braces is either a named token
/// (<c>{camera}</c>, <c>{kind}</c>) or a .NET date format applied to the capture date.
/// </summary>
internal sealed class FolderPattern
{
    public const string Default = "{yyyy}/{yyyy}_{MM}/{yyyy}_{MM}_{dd}";

    private const string CameraToken = "camera";
    private const string KindToken = "kind";
    private const string UnknownCamera = "Unknown camera";

    // Same rules on every platform, so a pattern that works on one machine works on all of them.
    private static readonly char[] ForbiddenCharacters = ['<', '>', ':', '"', '|', '?', '*'];

    private readonly IReadOnlyList<IReadOnlyList<Part>> _segments;

    private FolderPattern(string text, IReadOnlyList<IReadOnlyList<Part>> segments)
    {
        Text = text;
        _segments = segments;
    }

    private readonly record struct Part(string Value, bool IsToken);

    public string Text { get; }

    public static FolderPattern Parse(string text) =>
        TryParse(text, out var pattern, out var error) ? pattern! : throw new FormatException(error);

    public static bool TryParse(string text, out FolderPattern? pattern, out string? error)
    {
        pattern = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "The pattern is empty.";
            return false;
        }

        if (Path.IsPathRooted(text) || text[0] is '/' or '\\')
        {
            error = "The pattern must be relative to the destination folder.";
            return false;
        }

        var segments = new List<IReadOnlyList<Part>>();
        foreach (var segment in text.Split('/', '\\'))
        {
            if (!TryParseSegment(segment, out var parts, out error))
            {
                return false;
            }

            segments.Add(parts);
        }

        pattern = new FolderPattern(text, segments);
        error = null;
        return true;
    }

    /// <summary>The folder for one file, relative to the destination root.</summary>
    public string Format(DateTime date, MediaKind kind, string? camera)
    {
        var folders = new string[_segments.Count];
        for (var i = 0; i < folders.Length; i++)
        {
            var folder = new StringBuilder();
            foreach (var part in _segments[i])
            {
                folder.Append(part.IsToken ? Expand(part.Value, date, kind, camera) : part.Value);
            }

            folders[i] = folder.ToString();
        }

        return Path.Combine(folders);
    }

    private static string Expand(string token, DateTime date, MediaKind kind, string? camera) => token switch
    {
        CameraToken => SafeFolderName(camera) ?? UnknownCamera,
        KindToken => kind == MediaKind.Video ? "Videos" : "Photos",
        // A lone letter would be read as a standard format ("d" is a whole short date).
        _ => date.ToString(token.Length == 1 ? "%" + token : token, CultureInfo.InvariantCulture),
    };

    private static bool TryParseSegment(string segment, out List<Part> parts, out string? error)
    {
        parts = [];
        var literal = new StringBuilder();
        for (var i = 0; i < segment.Length; i++)
        {
            var c = segment[i];
            if (c == '}')
            {
                error = "Found '}' without a matching '{'.";
                return false;
            }

            if (c != '{')
            {
                literal.Append(c);
                continue;
            }

            var end = segment.IndexOf('}', i);
            if (end < 0)
            {
                error = "Found '{' without a matching '}'.";
                return false;
            }

            var token = segment[(i + 1)..end];
            if (!IsKnownToken(token))
            {
                error = $"Unknown token '{{{token}}}'. Use {{camera}}, {{kind}} or a date format such as {{yyyy}}, {{MM}}, {{dd}} or {{MMMM}}.";
                return false;
            }

            if (literal.Length > 0)
            {
                parts.Add(new Part(literal.ToString(), IsToken: false));
                literal.Clear();
            }

            parts.Add(new Part(token, IsToken: true));
            i = end;
        }

        if (literal.Length > 0)
        {
            parts.Add(new Part(literal.ToString(), IsToken: false));
        }

        var fixedText = string.Concat(parts.Where(p => !p.IsToken).Select(p => p.Value));
        if (parts.Count == 0 || (parts.TrueForAll(p => !p.IsToken) && fixedText.Trim() is "" or "." or ".."))
        {
            error = "Every folder in the pattern needs a name, and '.' and '..' are not allowed.";
            return false;
        }

        if (fixedText.IndexOfAny(ForbiddenCharacters) >= 0 || fixedText.Any(char.IsControl))
        {
            error = $"The pattern contains a character that is not allowed in folder names ({string.Join(' ', ForbiddenCharacters)}).";
            return false;
        }

        if (parts[^1].Value is [.., '.' or ' '])
        {
            error = "A folder name cannot end with a dot or a space.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool IsKnownToken(string token) =>
        token is CameraToken or KindToken
        || (token.Length > 0 && token.All(c => c is 'y' or 'M' or 'd' or 'H' or '-' or '_' or '.' or ' ')
                             && token.Any(char.IsLetter));

    private static string? SafeFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var safe = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            safe.Append(c is '/' or '\\' || char.IsControl(c) || Array.IndexOf(ForbiddenCharacters, c) >= 0 ? '_' : c);
        }

        var trimmed = safe.ToString().Trim().TrimEnd('.');
        return trimmed.Length == 0 ? null : trimmed;
    }
}
