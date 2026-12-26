using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Studio;

internal static class ConnectionTests
{
    internal static async Task Check()
    {
        var folder = Directory.CreateTempSubdirectory("StudioSetup-");
        try
        {
            var local = new DesktopSetupPreferences(folder.FullName);
            if (local.TermsAccepted || local.LoadKey() != "") throw new Exception("Fresh install is not empty.");
            local.AcceptTerms();
            local.Remember("fixture");
            var restored = new DesktopSetupPreferences(folder.FullName);
            if (!restored.TermsAccepted || restored.LoadKey() != "fixture") throw new Exception("Setup restore failed.");
            restored.ForgetKey();
            if (local.LoadKey() != "" || !local.TermsAccepted) throw new Exception("Key reset failed.");
        }
        finally { folder.Delete(true); }
        ReleaseChecks.Verify();
        await ReferenceChecks.Verify();
        if (!SceneHost.MatchesEdition("4.x","4.3.2") || !SceneHost.MatchesEdition("4.3","4.3.2") ||
            SceneHost.MatchesEdition("4.3","4.30.0") || SceneHost.MatchesEdition("2025","2026"))
            throw new Exception("Incorrect connector edition matching.");
        CheckRhinoRegistration();
        CheckSnapshotPrivacy();
        await CheckOptionalViewPayload();
        using var http=new HttpClient(new RouterFixture());
        await RouterAccess.Verify("fixture",http);
        try {await RouterAccess.Verify("invalid",http);throw new Exception("Invalid key accepted");}
        catch(IOException ex) when(ex.Message.Contains("401")){}
        var models=await RouterAccess.Models("fixture",http);
        if(models.Length!=2 || models[0].Id!="design/new" || !models[0].Tools || models[1].Tools
            || !new RouterModelCatalog(models).SupportsVision("design/new") || models[1].Vision)
            throw new Exception("Catalog order, tool calling or vision capability detection failed.");
        CheckModelCatalog();
        using var ws=new Workspace(new RouterFixture());
        foreach(bool build in new[]{false,true}){
            var answer=await ws.Chat("SketchUp",build?"custom/build":"custom/chat","fixture",new JsonArray(),build,_=>{},_=>{});
            if(answer!="OK")throw new Exception("Manual model selection failed.");
        }
        using var streaming=new Workspace(new StreamFixture());
        var text=new StringBuilder();
        var final=await streaming.Chat("Rhino","vendor/chat","fixture",new JsonArray(),false,_=>{},_=>{},partial:t=>text.Append(t));
        if(final!="سلام دنیا" || final!=text.ToString())throw new Exception("Unicode streaming failed");
        Console.WriteLine("PASS key gate, invalid key, live catalog schema, ordering, tool filter, manual Chat/Build IDs, OpenRouter-only dispatch and streaming (simulated responses).");
    }

    static void CheckRhinoRegistration()
    {
        using var root = new RhinoRegistrationFixture();
        var minimum = new Version(0, 8, 4);
        root.AddBridge("0.8.4");
        if (HostSetup.HasRhinoRegistration(root.Path, minimum))
            throw new Exception("A Rhino bridge file without an active Yak registration was accepted.");
        File.WriteAllText(System.IO.Path.Combine(root.Path, "manifest.txt"), "0.8.3\n0.8.5\n");
        root.AddBridge("0.8.3");
        if (HostSetup.HasRhinoRegistration(root.Path, minimum))
            throw new Exception("An old bridge or a registration with a missing plug-in was accepted.");
        root.AddBridge("0.8.5");
        if (!HostSetup.HasRhinoRegistration(root.Path, minimum))
            throw new Exception("A newer active bridge with its plug-in present was rejected.");
        Console.WriteLine("PASS Rhino Yak registration, missing plug-in and compatible upgrade.");
    }

    sealed class RhinoRegistrationFixture : IDisposable
    {
        readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("studio-rhino-registration-");
        internal string Path => directory.FullName;

        internal void AddBridge(string version) =>
            File.WriteAllText(System.IO.Path.Combine(directory.CreateSubdirectory(version).FullName, "ArchiTecStudioNative.rhp"), "");

        public void Dispose() => directory.Delete(recursive: true);
    }

    static void CheckModelCatalog()
    {
        string[] providers = ["openai", "anthropic", "google", "deepseek"];
        var catalog = new RouterModelCatalog(
        [
            new("openai/sample:batch", "Batch variant", 10, true),
            new("~google/alias", "Latest alias", 10, true),
            new("openai/chat-only", "Chat only", 9, false),
            ..providers.SelectMany(provider => Enumerable.Range(1, 4)
                .Reverse().Select(version => new RouterModel($"{provider}/model-{version}", $"{provider} version {version}", version, true))),
            new("custom/office", "Office assistant", 0, true)
        ]);
        var chat = catalog.Options(build: false, browseAll: false);
        var build = catalog.Options(build: true, browseAll: false);
        if (chat.Length != 12 || build.Length != 12 || chat.GroupBy(model => model.Id.Split('/')[0]).Any(group => group.Count() != 3)
            || chat.Any(model => model.Id.StartsWith('~') || model.Id.Contains(':'))
            || !chat.Any(model => model.Id == "openai/chat-only") || build.Any(model => !model.Tools))
            throw new Exception("The recommended catalog must be limited, balanced and compatible with the selected mode.");
        if (catalog.Options(build: false, browseAll: true, "OFFICE ASSISTANT").Single().Id != "custom/office"
            || catalog.Options(build: true, browseAll: true, "CHAT-ONLY").Length != 0
            || catalog.Validate(new("openai/chat-only", "custom/office")) != null
            || catalog.Validate(new("custom/office", "openai/chat-only")) == null
            || catalog.Validate(new("missing/model", "custom/office")) == null)
            throw new Exception("Full-catalog search or validation of exact model IDs failed.");
        var restricted = new RouterModelCatalog([new("custom/office", "Office assistant", 0, true)]);
        if (restricted.Options(build: true, browseAll: false).Single().Id != "custom/office")
            throw new Exception("The shortlist must support keys without the featured providers.");
        Console.WriteLine("PASS recommended model caps, provider balance, catalog search, restricted keys and exact model validation.");
    }

    static void CheckSnapshotPrivacy()
    {
        var source = new JsonArray(Wire.Node(new { role = "user", content = "What is the volume?" }));
        var context = new JsonObject
        {
            ["document"] = "Work-1",
            ["file"] = "C:/private/Work-1.3dm",
            ["volume"] = 25
        };
        var snapshot = ActiveDocumentSnapshot.Create("Rhino · 9", context).ProviderData();
        var messages = Workspace.ProviderMessages(source, new JsonArray(snapshot));
        if (source.ToJsonString().Contains("Work-1") || messages.ToJsonString().Contains("C:/private") ||
            !messages.ToJsonString().Contains("Work-1") || !messages.ToJsonString().Contains("volume"))
            throw new Exception("Fresh geometry should be included only in the provider request, with the local path removed.");
    }

    static async Task CheckOptionalViewPayload()
    {
        const string question = "Which elements are visible?";
        const string image = "data:image/png;base64,fixture-image";
        var source = new JsonArray(Wire.Node(new { role = "system", content = Workspace.SystemPrompt }),
            Wire.Node(new { role = "user", content = question }));
        var original = source.DeepClone();
        var context = new JsonArray(Wire.Node(new { document = "Study-1", view = "Perspective" }));
        var views = new JsonArray(
            Wire.Node(new { type = "text", text = "Current document view · Rhino" }),
            Wire.Node(new { type = "image_url", image_url = new { url = image } }));
        var outgoing = Workspace.ProviderMessages(source, context, views);

        if (outgoing[^1]?["content"] is not JsonArray parts || parts.Count != 4 ||
            !(parts[0]?["text"]?.ToString().Contains("Study-1") ?? false) ||
            (string?)parts[1]?["text"] != question || (string?)parts[2]?["text"] != "Current document view · Rhino" ||
            (string?)parts[3]?["image_url"]?["url"] != image ||
            !(outgoing[0]?["content"]?.ToString().Contains("Chat cannot modify documents") ?? false))
            throw new Exception("Chat must include a view beside the question and its read-only document snapshot.");

        parts[3]!["image_url"]!["url"] = "changed";
        if (!JsonNode.DeepEquals(source, original) || (string?)views[1]?["image_url"]?["url"] != image)
            throw new Exception("Appending the read-only view mutated local conversation or view data.");

        var textOnly = Workspace.ProviderMessages(source, context, new JsonArray());
        if (textOnly[^1]?["content"] is not JsonValue text || !text.ToString().EndsWith(question, StringComparison.Ordinal))
            throw new Exception("Chat with view disabled must retain the text-only snapshot.");
        if (!JsonNode.DeepEquals(Workspace.ProviderMessages(source, null, views), original))
            throw new Exception("A view must not be sent without verified document context.");

        using var provider = new BuildWithoutViewFixture();
        using var workspace = new Workspace(provider);
        var answer = await workspace.Chat("SketchUp", "test/build", "", source, true, _ => { }, _ => { },
            documentRead: _ => throw new Exception("Build unexpectedly requested a read-only Chat snapshot."),
            includeView: true);
        if (answer != "Build without a view")
            throw new Exception("Build did not reach the provider without automatic view capture.");
        Console.WriteLine("PASS optional view isolation from conversation history and Build requests.");
    }

    sealed class BuildWithoutViewFixture : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var payload = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            var messages = payload["messages"]!.AsArray();
            if (payload["tools"] is not JsonArray { Count: > 0 } ||
                messages[^1]?["content"] is not JsonValue text || text.ToString() != "Which elements are visible?")
                throw new Exception("Build must receive the original message with tools and without automatic view attachment.");
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Build without a view\"}}]}")
            };
        }
    }

    internal static async Task CheckLiveChat(string host)
    {
        using var provider = new LiveChatFixture();
        using var workspace = new Workspace(provider);
        var messages = new JsonArray(Wire.Node(new { role = "user", content = "Describe my active document." }));
        ActiveDocumentSnapshot? observed = null;
        var answer = await workspace.Chat(host, "test/live", "", messages, false, _ => { }, _ => { },
            documentRead: snapshot => observed = snapshot);
        if (observed?.Document == null || answer != "Snapshot received" ||
            provider.Payload == null || !provider.Payload.Contains(observed.Document) ||
            messages.ToJsonString().Contains("Studio active document snapshot"))
            throw new Exception("Live host context was not used for Chat.");
        Console.WriteLine($"PASS {host} live Chat snapshot · {observed.Edition} · {observed.Document} · {observed.View}");
    }

    sealed class LiveChatFixture : HttpMessageHandler
    {
        internal string? Payload { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Payload = await request.Content!.ReadAsStringAsync(cancellationToken);
            var data = JsonNode.Parse(Payload)!;
            if (data["tools"] != null || !Payload.Contains("Studio active document snapshot"))
                throw new Exception("Chat did not send a read-only snapshot.");
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Snapshot received\"}}]}")
            };
        }
    }

    sealed class RouterFixture : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(request.RequestUri?.Host!="openrouter.ai")throw new Exception("Unexpected provider");
            if(request.Headers.Authorization?.Parameter!="fixture")return new(HttpStatusCode.Unauthorized);
            object body;
            switch(request.RequestUri.AbsolutePath){
                case "/api/v1/key": body=new {data=new {label="sample"}};break;
                case "/api/v1/models/user":
                    var architecture=new {input_modalities=new[]{"text"},output_modalities=new[]{"text"}};
                    body=new {data=new object[]{
                        new {id="chat/old",created=1,architecture,supported_parameters=Array.Empty<string>()},
                        new {id="design/new",name="Design model",created=2,
                            architecture=new {input_modalities=new[]{"text","image"},output_modalities=new[]{"text"}},supported_parameters=new[]{"tools"}},
                        new {id="video/only",architecture=new {input_modalities=new[]{"video"},output_modalities=new[]{"text"}}},
                        new {id="image/only",architecture=new {input_modalities=new[]{"text"},output_modalities=new[]{"image"}}},
                        new {id="no/chat",architecture,endpoints=new[]{"/api/v1/embeddings"}}
                    }};break;
                case "/api/v1/chat/completions":
                    var payload=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
                    bool build=payload["tools"] is JsonArray;
                    if((string?)payload["model"]!=(build?"custom/build":"custom/chat"))throw new Exception("Wrong model");
                    if(build && (bool?)payload["provider"]?["require_parameters"]!=true)throw new Exception("Build routing missing");
                    body=new {choices=new[]{new {message=new {role="assistant",content="OK"}}}};break;
                default:throw new Exception("Unexpected endpoint");
            }
            return new(HttpStatusCode.OK){Content=new StringContent(Wire.Node(body).ToJsonString(),Encoding.UTF8,"application/json")};
        }
    }
}
