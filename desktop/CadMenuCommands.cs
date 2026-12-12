using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Studio;

internal static partial class CadMenuCommands
{
    [GeneratedRegex(@"^(?:\^C){0,2}[_.]{0,2}(?<name>-?[0-9A-Z][0-9A-Z_]{1,39})[;\s]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SingleCommand();

    internal static string[] Read(object application)
    {
        var commands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        dynamic app = application;
        try
        {
            foreach (dynamic group in app.MenuGroups)
            {
                string path = group.MenuFileName;
                ReadPackage(path, commands);
            }
        }
        catch (COMException) { }
        return commands.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void ReadPackage(string path, HashSet<string> commands)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !Path.GetExtension(path).Equals(".cuix", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            using var package = ZipFile.OpenRead(path);
            var entry = package.GetEntry("MenuGroup.cui");
            if (entry == null || entry.Length > 16_000_000) return;
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 16_000_000
            });
            foreach (var element in XDocument.Load(reader).Descendants("Command"))
            {
                var match = SingleCommand().Match(element.Value.Trim());
                if (match.Success) commands.Add(match.Groups["name"].Value.ToUpperInvariant());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or InvalidDataException)
        {
            // Stale or unreadable menus do not block access to Studio's built-in catalog.
        }
    }
}
