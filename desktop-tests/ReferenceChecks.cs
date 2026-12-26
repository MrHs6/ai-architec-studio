using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Studio;

internal static class ReferenceChecks
{
    internal static async Task Verify()
    {
        var root = Directory.CreateTempSubdirectory("StudioRefs-");
        try
        {
            var id = Guid.NewGuid();
            var archive = new ChatArchive(null, root.FullName);
            ChatReference FileOf(string name, string content)
            {
                var path = Path.Combine(root.FullName, name);
                File.WriteAllText(path, content);
                return new ChatReference(path);
            }
            var pdf = FileOf("plan.pdf","%PDF-1.7\nreference");
            var python = FileOf("tool.py","print('نقشه')");
            var batch = new ChatReferences();
            batch.Add([pdf,python]);
            void MustReject(Action test)
            {
                try { test(); throw new Exception("Invalid reference accepted."); }
                catch (IOException) { }
            }
            MustReject(() => batch.Add([python]));
            var large = FileOf("large.txt", "a");
            using (var stream = File.OpenWrite(large.FilePath!)) stream.SetLength(ChatArchive.MaxReferenceBytes);
            MustReject(() => batch.Add([large]));
            batch.Add([FileOf("doc.cs","class StudioTest {}"), FileOf("data.csv","room,area"),
                FileOf("project.json","{\"floor\":2}"), FileOf("report.md","brief"),
                FileOf("outline.lsp","(defun c:shape ())"), new ChatReference(null,[1,2,3])]);
            MustReject(() => batch.Add([FileOf("extra.txt","overflow")]));
            if (batch.Items.Count != 8 || !batch.HasView) throw new Exception("Batch size changed.");
            var user = await batch.Message("Compare", archive, id, _ => throw new Exception());
            var history = new JsonArray(Wire.Node(new { role="system", content=Workspace.SystemPrompt }),user);
            using var provider = new ReferenceProvider(root.FullName);
            using var workspace = new Workspace(provider);
            var response = await workspace.Chat("SketchUp","fixture","",history,false,_=>{},_=>{},probe:true);
            if (response != "received") throw new Exception("No reference response.");
            archive.Save(id,"",history);
            var saved = archive.List().Single().Messages;
            if (saved.ToJsonString().Contains("base64,") || batch.Items.Any(f=>!ChatArchive.DisplayText(saved[1]!).Contains(f.Name)))
                throw new Exception("Reference history failed.");
            batch.Remove(pdf);
            if (batch.Items.Count != 7 || batch.Items.Contains(pdf)) throw new Exception("Removal failed.");
            batch.Clear();
            batch.Add([FileOf("other.bin","never-transmit")]);
            var unknown = await batch.Message("",archive,id,_=>throw new Exception());
            if (unknown.ToJsonString().Contains("never-transmit") || !unknown.ToJsonString().Contains("Only the name and size"))
                throw new Exception("Unsupported binary payload leaked.");
            batch.Clear();
            batch.Add([FileOf("broken.pdf","not pdf")]);
            try { await batch.Message("",archive,id,_=>throw new Exception()); throw new Exception("Invalid PDF accepted."); }
            catch (IOException) { }
            Console.WriteLine("PASS eight mixed references, HTTP payload, local history, invalid PDF, size, duplicate, removal and ninth file.");
        }
        finally { root.Delete(true); }
    }

    sealed class ReferenceProvider(string folder) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var payload = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
            var user = payload["messages"]![1]!;
            var parts = user["content"]!.AsArray();
            string text = string.Join("\n",parts.Select(x => (string?)x!["text"]));
            var file = parts.Single(x => (string?)x!["type"]=="file")!["file"]!;
            if (user["studio_reference"] != null || text.Contains(folder) || text.Contains("never-transmit") ||
                new[]{"print('نقشه')","class StudioTest","room,area","\"floor\":2","brief","defun c:shape"}.Any(s=>!text.Contains(s)) ||
                (string?)file["filename"] != "plan.pdf" ||
                (string?)file["file_data"] != "data:application/pdf;base64,"+Convert.ToBase64String(Encoding.UTF8.GetBytes("%PDF-1.7\nreference")) ||
                (string?)parts[^1]!["image_url"]!["url"] != "data:image/png;base64,AQID")
                throw new Exception("Wrong multimodal provider request.");
            return new(HttpStatusCode.OK) {
                Content = new StringContent("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"received\"}}]}")
            };
        }
    }
}
