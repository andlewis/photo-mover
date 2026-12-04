using System.Buffers.Binary;
using System.Text;

namespace PhotoMover.Tests;

/// <summary>
/// Builds the smallest files a metadata parser will accept as a JPEG or a QuickTime movie, so
/// tests exercise real parsing without binary fixtures in the repository.
/// </summary>
internal static class TestMedia
{
    private const ushort Make = 0x010F;
    private const ushort Model = 0x0110;
    private const ushort DateTimeModified = 0x0132;
    private const ushort ExifIfdPointer = 0x8769;
    private const ushort DateTimeOriginal = 0x9003;
    private const ushort DateTimeDigitized = 0x9004;

    /// <param name="salt">Extra bytes that make otherwise equal files differ in content.</param>
    public static byte[] Jpeg(
        DateTime? taken = null,
        DateTime? digitized = null,
        DateTime? modified = null,
        string? make = null,
        string? model = null,
        string? xmpCreateDate = null,
        string? salt = null)
    {
        using var jpeg = new MemoryStream();
        jpeg.Write([0xFF, 0xD8]);

        if (taken is not null || digitized is not null || modified is not null || make is not null || model is not null)
        {
            var sub = new SortedDictionary<ushort, string>();
            if (taken is { } t) sub[DateTimeOriginal] = ExifDate(t);
            if (digitized is { } d) sub[DateTimeDigitized] = ExifDate(d);

            var main = new SortedDictionary<ushort, string>();
            if (make is not null) main[Make] = make;
            if (model is not null) main[Model] = model;
            if (modified is { } m) main[DateTimeModified] = ExifDate(m);

            WriteSegment(jpeg, 0xE1, [.. "Exif\0\0"u8, .. Tiff(main, sub)]);
        }

        if (xmpCreateDate is not null)
        {
            var packet =
                "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
                $"<rdf:Description rdf:about=\"\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmp:CreateDate=\"{xmpCreateDate}\"/>" +
                "</rdf:RDF></x:xmpmeta>";
            WriteSegment(jpeg, 0xE1, [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. Encoding.UTF8.GetBytes(packet)]);
        }

        if (salt is not null)
        {
            WriteSegment(jpeg, 0xFE, Encoding.UTF8.GetBytes(salt));
        }

        jpeg.Write([0xFF, 0xD9]);
        return jpeg.ToArray();
    }

    /// <param name="brand">"qt  " for a .mov, "isom" or "mp42" for an .mp4.</param>
    public static byte[] Movie(DateTime createdUtc, string brand = "qt  ")
    {
        var seconds = (uint)(createdUtc - new DateTime(1904, 1, 1)).TotalSeconds;

        var header = new byte[100];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), seconds);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), seconds);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), 600); // time scale
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(20), 0x00010000); // rate 1.0
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(24), 0x0100); // volume 1.0
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(96), 1); // next track id

        var brandBytes = Encoding.ASCII.GetBytes(brand);
        return [.. Box("ftyp", [.. brandBytes, 0, 0, 0, 0, .. brandBytes]), .. Box("moov", Box("mvhd", header))];
    }

    private static string ExifDate(DateTime date) => date.ToString("yyyy:MM:dd HH:mm:ss");

    private static byte[] Box(string type, byte[] payload)
    {
        var box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type, box.AsSpan(4));
        payload.CopyTo(box, 8);
        return box;
    }

    private static void WriteSegment(Stream jpeg, byte marker, byte[] payload)
    {
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)(payload.Length + 2));
        jpeg.Write([0xFF, marker]);
        jpeg.Write(length);
        jpeg.Write(payload);
    }

    /// <summary>A little-endian TIFF with a main directory that points at an Exif sub-directory.</summary>
    private static byte[] Tiff(SortedDictionary<ushort, string> main, SortedDictionary<ushort, string> sub)
    {
        const int MainOffset = 8;
        var mainEntries = main.Count + 1; // plus the pointer to the sub-directory
        var subOffset = MainOffset + DirectorySize(mainEntries, main.Values);

        using var tiff = new MemoryStream();
        using var writer = new BinaryWriter(tiff);
        writer.Write("II"u8);
        writer.Write((ushort)42);
        writer.Write((uint)MainOffset);
        WriteDirectory(writer, MainOffset, main, pointer: (ExifIfdPointer, (uint)subOffset));
        WriteDirectory(writer, subOffset, sub, pointer: null);
        return tiff.ToArray();
    }

    private static int DirectorySize(int entries, IEnumerable<string> values) =>
        2 + (12 * entries) + 4 + values.Where(v => v.Length + 1 > 4).Sum(v => v.Length + 1);

    private static void WriteDirectory(BinaryWriter writer, int offset, SortedDictionary<ushort, string> strings, (ushort Tag, uint Value)? pointer)
    {
        var entries = strings.Count + (pointer is null ? 0 : 1);
        var dataOffset = offset + 2 + (12 * entries) + 4;
        var data = new MemoryStream();

        writer.Write((ushort)entries);
        foreach (var (tag, value) in strings)
        {
            var bytes = Encoding.ASCII.GetBytes(value + "\0");
            writer.Write(tag);
            writer.Write((ushort)2); // ASCII
            writer.Write((uint)bytes.Length);
            if (bytes.Length <= 4)
            {
                // Values that fit in the four-byte slot live there instead of being pointed at.
                writer.Write(bytes);
                writer.Write(new byte[4 - bytes.Length]);
                continue;
            }

            writer.Write((uint)(dataOffset + data.Length));
            data.Write(bytes);
        }

        if (pointer is { } p)
        {
            writer.Write(p.Tag);
            writer.Write((ushort)4); // LONG
            writer.Write(1u);
            writer.Write(p.Value);
        }

        writer.Write(0u); // no further directories
        writer.Write(data.ToArray());
    }
}
