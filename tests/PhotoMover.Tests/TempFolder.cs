namespace PhotoMover.Tests;

/// <summary>A scratch directory holding a source and a destination, deleted when the test ends.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Root = FileSystem.Normalize(Path.Combine(Path.GetTempPath(), "photo-mover-tests", Guid.NewGuid().ToString("N")));
        Source = Directory.CreateDirectory(Path.Combine(Root, "in")).FullName;
        Destination = Directory.CreateDirectory(Path.Combine(Root, "out")).FullName;
        Journals = Path.Combine(Root, "journals");
    }

    public string Root { get; }

    public string Source { get; }

    public string Destination { get; }

    public string Journals { get; }

    public OrganizeOptions Options => new(Source, Destination, FolderPattern.Parse(FolderPattern.Default));

    /// <summary>Writes a file below the root, creating folders as needed, and returns its full path.</summary>
    public string Write(string relativePath, byte[] content)
    {
        var path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    public string PathOf(string relativePath) => Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public bool Exists(string relativePath) => File.Exists(PathOf(relativePath));

    /// <summary>Every file below the root, as forward-slash relative paths in a stable order.</summary>
    public string[] Files(string below = "") =>
        [.. Directory.EnumerateFiles(PathOf(below), "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)];

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is not worth failing a test over.
        }
    }
}
