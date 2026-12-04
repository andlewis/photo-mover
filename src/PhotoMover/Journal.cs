using System.Text.Json;
using System.Text.Json.Serialization;

namespace PhotoMover;

internal enum JournalOperation
{
    Move,
    Copy,

    /// <summary>The source was deleted because the destination already held the same file.</summary>
    Prune,
}

internal sealed record JournalHeader(int Version, DateTimeOffset Started, string Source, string Destination);

/// <param name="Size">Size of the destination file once the operation finished.</param>
/// <param name="ModifiedUtc">Modified time of the destination file once the operation finished.</param>
/// <param name="Replaced">A different file was at the destination and is gone; undo cannot bring it back.</param>
internal sealed record JournalEntry(
    JournalOperation Operation,
    string Source,
    string Destination,
    long Size,
    DateTime ModifiedUtc,
    bool Replaced = false);

[JsonSourceGenerationOptions(UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(JournalHeader))]
[JsonSerializable(typeof(JournalEntry))]
internal sealed partial class JournalJson : JsonSerializerContext;

/// <summary>
/// Records each change as it happens, one JSON object per line, so a run can be reversed even
/// if it was interrupted. The file is only created once there is something to record.
/// </summary>
internal sealed class JournalWriter(string directory, JournalHeader header) : IDisposable
{
    private StreamWriter? _writer;

    public string? Path { get; private set; }

    public int Entries { get; private set; }

    public void Record(JournalEntry entry)
    {
        if (_writer is null)
        {
            Directory.CreateDirectory(directory);
            Path = System.IO.Path.Combine(directory, $"{header.Started.LocalDateTime:yyyyMMdd-HHmmss-fff}{Journal.Extension}");
            _writer = new StreamWriter(Path) { AutoFlush = true };
            _writer.WriteLine(JsonSerializer.Serialize(header, JournalJson.Default.JournalHeader));
        }

        _writer.WriteLine(JsonSerializer.Serialize(entry, JournalJson.Default.JournalEntry));
        Entries++;
    }

    public void Dispose() => _writer?.Dispose();
}

internal static class Journal
{
    public const int Version = 1;
    public const string Extension = ".journal.jsonl";
    private const string UndoneSuffix = ".undone";

    public static string DefaultDirectory { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "photo-mover",
        "journals");

    /// <summary>The most recent run that has not been undone yet.</summary>
    public static string? FindLatest(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*" + Extension).Order(StringComparer.Ordinal).LastOrDefault()
            : null;

    public static (JournalHeader Header, IReadOnlyList<JournalEntry> Entries) Read(string path)
    {
        using var reader = new StreamReader(path);
        var header = reader.ReadLine() is { Length: > 0 } first
            ? JsonSerializer.Deserialize(first, JournalJson.Default.JournalHeader)
            : null;
        if (header is null || header.Version != Version)
        {
            throw new InvalidDataException($"'{path}' is not a photo-mover journal this version can read.");
        }

        var entries = new List<JournalEntry>();
        while (reader.ReadLine() is { } line)
        {
            // A run killed mid-write can leave a torn last line; everything before it still counts.
            try
            {
                if (JsonSerializer.Deserialize(line, JournalJson.Default.JournalEntry) is { } entry)
                {
                    entries.Add(entry);
                }
            }
            catch (JsonException) when (reader.EndOfStream)
            {
            }
        }

        return (header, entries);
    }

    /// <summary>Takes a journal out of the running for <see cref="FindLatest"/> while keeping it for reference.</summary>
    public static void MarkUndone(string path) => File.Move(path, path + UndoneSuffix, overwrite: true);
}
