using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Studio;

// Only the public release feed is queried. Never share a provider client or key.
internal sealed record StudioUpdate(Version Number)
{
    internal const string Releases = "https://github.com/MrHs6/ai-architec-studio/releases";
    internal const string Feed = "https://api.github.com/repos/MrHs6/ai-architec-studio/releases/latest";
    internal string FileName => $"AI-Archi-Tec-Studio-{Number}-x64.msi";
    internal string Download => $"{Releases}/download/v{Number}/{FileName}";
    internal static Version Installed => new(typeof(StudioUpdate).Assembly.GetName().Version!.ToString(3));

    internal static StudioUpdate Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString();
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean() ||
            tag == null || !Regex.IsMatch(tag, @"\Av[0-9]+\.[0-9]+\.[0-9]+\z") ||
            !Version.TryParse(tag[1..], out var version) || tag != "v" + version)
            throw new InvalidDataException("Expected a stable Studio release.");

        var release = new StudioUpdate(version);
        // Construct the URL locally and require a matching, fully uploaded Windows asset.
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
            if (asset.GetProperty("name").GetString() == release.FileName &&
                asset.GetProperty("state").GetString() == "uploaded" &&
                asset.GetProperty("size").GetInt64() > 0 &&
                asset.GetProperty("browser_download_url").GetString() == release.Download)
                return release;
        throw new InvalidDataException("No matching Windows installer.");
    }

    internal static async Task<StudioUpdate> Latest(CancellationToken token)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1024 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AI-Archi-Tec-Studio/" + Installed);
        return Parse(await client.GetStringAsync(Feed, token));
    }
}
