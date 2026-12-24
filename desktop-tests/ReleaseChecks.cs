using System.Text.Json;
using System.Text.Json.Nodes;
using Studio;

internal static class ReleaseChecks
{
    internal static void Verify()
    {
        var next = new StudioUpdate(new Version(0, 12, 0));
        string Release(string tag, string url, bool preview = false) => JsonSerializer.Serialize(new
        {
            tag_name = tag, draft = false, prerelease = preview,
            assets = new[] { new { name = next.FileName, state = "uploaded", size = 1234, browser_download_url = url } }
        });
        if (StudioUpdate.Parse(Release("v0.12.0", next.Download)) != next ||
            next.Number <= new Version(0, 9, 6)) throw new Exception("Stable update comparison failed.");
        foreach (var invalid in new[] {
            Release("v0.12.0", next.Download, true), Release("v0.12.0", "https://example.com/installer.msi"),
            Release("v0.11.0", next.Download), Release("v0.12.0-rc", next.Download)
        })
        {
            try { StudioUpdate.Parse(invalid); throw new Exception("Unexpected release accepted."); }
            catch (InvalidDataException) { }
        }
        var dir = Directory.CreateTempSubdirectory("StudioHistory-");
        try
        {
            var archive = new ChatArchive(null, dir.FullName);
            var id = Guid.NewGuid();
            var history = new JsonArray(new JsonObject { ["role"]="system", ["content"]="prompt" });
            archive.Save(id, "طرح", history);
            var root = dir.GetDirectories().Single();
            File.WriteAllText(Path.Combine(root.FullName, "invalid.json"), "{");
            var bad = Guid.NewGuid();
            File.WriteAllText(Path.Combine(root.FullName, bad.ToString("N")+".json"), JsonSerializer.Serialize(
                new ArchivedChat(bad, DateTimeOffset.UtcNow, "", new JsonArray(new JsonObject { ["role"]=17 }))));
            if (archive.List().Single().Draft != "طرح") throw new Exception("History recovery failed.");
            archive.Save(id, "", history);
            if (archive.List().Any()) throw new Exception("Cleared draft was restored.");
            history.Add(new JsonObject { ["role"]="user", ["content"]="Test" });
            archive.Save(id, "", history);
            if (archive.List().Single().Messages.Count != 2) throw new Exception("Lost conversation.");
        }
        finally { dir.Delete(true); }
        Console.WriteLine("PASS release validation, Persian drafts and damaged history recovery.");
    }
}
