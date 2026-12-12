using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Studio;

internal static partial class CadPdfMetadata
{
    // Some releases of AutoCAD's DWG To PDF driver omit /Length from their XML metadata stream.
    // Replace only that exact dictionary and preserve all offsets in the original xref table.
    [GeneratedRegex(@"(?m)^\d+ 0 obj\r?\n(?<body><</Subtype/XML/Type/Metadata>>stream\r?\n)(?<xml>[\s\S]*?)\r?\nendstream(?=\r?\nendobj)", RegexOptions.CultureInvariant)]
    private static partial Regex MissingMetadataLength();

    internal static void Repair(string file)
    {
        var info = new FileInfo(file);
        if (!info.Exists || info.Length is 0 or > 100 * 1024 * 1024) return;
        byte[] bytes = File.ReadAllBytes(file);
        string syntax = Encoding.Latin1.GetString(bytes);
        if (!syntax.Contains("/Subtype/XML/Type/Metadata>>stream", StringComparison.Ordinal)) return;
        bool repaired = false;
        foreach (Match match in MissingMetadataLength().Matches(syntax))
        {
            var xml = match.Groups["xml"];
            if (!xml.Value.TrimStart().StartsWith("<rdf:RDF", StringComparison.Ordinal)) continue;
            using var compressed = new MemoryStream();
            using (var stream = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
                stream.Write(bytes, xml.Index, xml.Length);
            var contents = compressed.ToArray();
            var dictionary = Encoding.ASCII.GetBytes($"<</Subtype/XML/Type/Metadata/Filter/FlateDecode/Length {contents.Length}>>stream\n");
            var suffix = "\nendstream"u8;
            var body = match.Groups["body"].Index;
            int capacity = match.Index + match.Length - body;
            if (dictionary.Length + contents.Length + suffix.Length > capacity)
                throw new IOException("AutoCAD wrote an invalid PDF metadata stream that could not be normalized.");
            bytes.AsSpan(body, capacity).Fill(0x20);
            dictionary.CopyTo(bytes, body);
            contents.CopyTo(bytes, body + dictionary.Length);
            suffix.CopyTo(bytes.AsSpan(body + dictionary.Length + contents.Length));
            repaired = true;
        }
        if (!repaired) return;
        var pending = file + ".tmp";
        try
        {
            File.WriteAllBytes(pending, bytes);
            File.Move(pending, file, overwrite: true);
        }
        finally { File.Delete(pending); }
    }
}
