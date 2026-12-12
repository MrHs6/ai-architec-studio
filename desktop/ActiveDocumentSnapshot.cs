using System.Text.Json.Nodes;

namespace Studio;

internal sealed record ActiveDocumentSnapshot(
    string Target, string? Document, string? View, string? Edition, int? ProcessId,
    JsonObject Context, JsonObject? Details)
{
    internal static ActiveDocumentSnapshot Create(string target, JsonObject context, JsonObject? details = null)
    {
        int? pid = int.TryParse(Value(context, "process_id", "pid"), out var parsed) ? parsed : null;
        var view = Value(context, "view", "active_view", "viewport", "scene");
        if (Workspace.HostName(target) == "Grasshopper" && details != null)
            view = Value(details, "active_definition", "document", "name") ?? view;
        return new(target, Value(context, "document", "document_name", "title", "name"), view,
            Value(context, "edition", "version"), pid, context, details);
    }

    static string? Value(JsonObject data, params string[] names)
    {
        foreach (var name in names)
            if (data[name] is JsonValue value && !string.IsNullOrWhiteSpace(value.ToString()))
                return value.ToString();
        return null;
    }

    internal JsonNode ProviderData()
    {
        var data = new JsonObject
        {
            ["host"] = Target,
            ["status"] = "active document read",
            ["document"] = Document,
            ["view"] = View,
            ["edition"] = Edition,
            ["context"] = Sanitized(Context)
        };
        if (Details != null) data["details"] = Sanitized(Details);
        return data;
    }

    static JsonNode? Sanitized(JsonNode? value, int depth = 0)
    {
        if (depth >= 12) return null;
        if (value is JsonObject map)
        {
            var clean = new JsonObject();
            foreach (var (key, member) in map)
            {
                if (key.ToLowerInvariant() is "path" or "filepath" or "file_path" or "document_path" or "file" or
                    "full_name" or "full_path" or "filename" or "session" or "process_id" or "pid") continue;
                if (key == "document_id" && member is JsonValue id && id.TryGetValue<string>(out var text) &&
                    (text.Contains(':') || text.Contains('/') || text.Contains('\\'))) continue;
                clean[key] = Sanitized(member, depth + 1);
            }
            return clean;
        }
        if (value is JsonArray array)
        {
            var clean = new JsonArray(array.Take(40).Select(item => Sanitized(item, depth + 1)).ToArray());
            if (array.Count > clean.Count)
                clean.Add(new JsonObject { ["omitted_items"] = array.Count - clean.Count });
            return clean;
        }
        if (value is JsonValue scalar && scalar.TryGetValue<string>(out var contents) && contents.Length > 512)
            return JsonValue.Create(contents[..512] + "…");
        return value?.DeepClone();
    }
}
