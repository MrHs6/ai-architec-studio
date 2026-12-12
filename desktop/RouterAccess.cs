using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace Studio;

internal sealed record RouterModel(string Id, string Name, long Created, bool Tools, bool Vision = false);
internal static class RouterAccess
{
    static readonly HttpClient Client=new(new HttpClientHandler{AllowAutoRedirect=false}) { Timeout=TimeSpan.FromSeconds(20) };

    static async Task<JsonNode> Get(string path,string key,HttpClient client)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,"https://openrouter.ai/api/v1/"+path);
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
        using var response=await client.SendAsync(request);
        if(!response.IsSuccessStatusCode)throw new IOException(Workspace.ProviderError("OpenRouter",(int)response.StatusCode));
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())?["data"] ?? throw new IOException("OpenRouter returned an incomplete response.");
    }

    internal static async Task Verify(string key,HttpClient? client=null)
    {
        if(await Get("key",key,client??Client) is not JsonObject info || info["label"]==null)
            throw new IOException("OpenRouter did not confirm this key.");
    }

    internal static async Task<RouterModel[]> Models(string key,HttpClient? client=null)
    {
        if (await Get("models/user", key, client ?? Client) is not JsonArray list)
            throw new IOException("OpenRouter returned an invalid model catalog.");
        return list.OfType<JsonObject>()
            .Where(model => model["id"] != null &&
                Includes(model["architecture"]?["output_modalities"] as JsonArray, "text") &&
                (model["architecture"]?["input_modalities"] is not JsonArray inputs || Includes(inputs, "text")) &&
                (model["endpoints"] is not JsonArray { Count: > 0 } endpoints || Includes(endpoints, "/api/v1/chat/completions")))
            .Select(model => new RouterModel((string)model["id"]!, (string?)model["name"] ?? (string)model["id"]!,
                (long?)model["created"] ?? 0, Includes(model["supported_parameters"] as JsonArray, "tools"),
                Includes(model["architecture"]?["input_modalities"] as JsonArray, "image")))
            .OrderByDescending(model => model.Created).ThenBy(model => model.Id, StringComparer.Ordinal)
            .DistinctBy(model => model.Id).ToArray();
    }

    static bool Includes(JsonArray? values, string value) =>
        values?.Any(item => (string?)item == value) == true;
}
