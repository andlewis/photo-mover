namespace PhotoMover;

internal static class FileSystem
{
    /// <summary>How this platform compares paths: Linux file systems tell <c>a.jpg</c> and <c>A.JPG</c> apart.</summary>
    public static StringComparer PathComparer { get; } =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    public static bool SamePath(string a, string b) => PathComparer.Equals(a, b);

    /// <summary>A full path with no trailing separator, so two spellings of one folder compare equal.</summary>
    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>True when <paramref name="path"/> is somewhere below <paramref name="folder"/>, but not the folder itself.</summary>
    public static bool IsInside(string path, string folder)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (path.Length <= folder.Length || !path.StartsWith(folder, comparison))
        {
            return false;
        }

        // A drive or file system root keeps its separator ("D:\", "/"); every other folder has lost it.
        return Path.EndsInDirectorySeparator(folder)
               || path[folder.Length] == Path.DirectorySeparatorChar
               || path[folder.Length] == Path.AltDirectorySeparatorChar;
    }

    /// <summary>
    /// Compares two files byte for byte. A file that cannot be read counts as different, which
    /// errs on the side of keeping both.
    /// </summary>
    public static bool HaveSameContent(string first, string second)
    {
        const int BufferSize = 128 * 1024;
        try
        {
            using var a = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);
            using var b = new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);
            if (a.Length != b.Length)
            {
                return false;
            }

            var bufferA = new byte[BufferSize];
            var bufferB = new byte[BufferSize];
            while (true)
            {
                var read = a.ReadAtLeast(bufferA, BufferSize, throwOnEndOfStream: false);
                if (b.ReadAtLeast(bufferB, BufferSize, throwOnEndOfStream: false) != read)
                {
                    return false;
                }

                if (read == 0)
                {
                    return true;
                }

                if (!bufferA.AsSpan(0, read).SequenceEqual(bufferB.AsSpan(0, read)))
                {
                    return false;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
