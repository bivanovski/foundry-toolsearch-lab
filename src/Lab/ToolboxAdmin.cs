using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Lab;

/// <summary>
/// Creates the three toolbox versions through the Foundry REST API.
///   A: storeops /v1 (original descriptions), all 40 tools visible
///   B: storeops /v1 + tool search
///   C: storeops /v2 (rewritten descriptions) + tool search + pins and search text
/// </summary>
public sealed class ToolboxAdmin(LabConfig cfg, Tokens tokens, HttpClient http)
{
    public static readonly string[] Labels = ["A", "B", "C"];

    /// <summary>
    /// Versions with tool search are subject to auto-pinning: Foundry pins tools a user has called, and the pins
    /// are kept per toolbox version (seen November 2026, one call was enough). The bench runs these on a fresh
    /// version every time so each run sees only what the version itself pins.
    /// </summary>
    public static bool UsesToolSearch(string label) => label is "B" or "C" or "D";

    public async Task<string> CreateVersionAsync(string label, CancellationToken ct)
    {
        var version = await PostVersionAsync(label, ct);
        cfg.SaveVersion(label, version);
        return version;
    }

    /// <summary>Creates a version from the same body as CreateVersionAsync, without saving it as the label's version.</summary>
    public async Task<string> PostVersionAsync(string label, CancellationToken ct)
    {
        var body = BuildVersion(label);
        var url = $"{cfg.ProjectEndpoint}/toolboxes/{cfg.ToolboxName}/versions?api-version=v1";
        var result = await SendAsync(HttpMethod.Post, url, body, ct);

        return result["version"]?.ToString()
            ?? throw new InvalidOperationException($"No version in response: {result.ToJsonString()}");
    }

    public async Task PromoteAsync(string label, CancellationToken ct)
    {
        var versions = cfg.LoadVersions();
        if (!versions.TryGetValue(label, out var version))
            throw new InvalidOperationException($"No saved version for {label}. Run: lab toolbox create {label}");

        var url = $"{cfg.ProjectEndpoint}/toolboxes/{cfg.ToolboxName}?api-version=v1";
        await SendAsync(HttpMethod.Patch, url, new JsonObject { ["default_version"] = version }, ct);
    }

    public JsonObject BuildVersion(string label)
    {
        var search = new JsonObject { ["type"] = "toolbox_search" };
        return label switch
        {
            "A" => new JsonObject
            {
                ["description"] = "Lab A: 40 store tools, original descriptions, all visible to the model",
                ["tools"] = new JsonArray(StoreOps("v1", null)),
            },
            "B" => new JsonObject
            {
                ["description"] = "Lab B: 40 store tools, original descriptions, tool search on",
                ["tools"] = new JsonArray(StoreOps("v1", null), search),
            },
            "C" => new JsonObject
            {
                ["description"] = "Lab C: 40 store tools, rewritten descriptions, tool search on, pins and search text",
                ["tools"] = new JsonArray(StoreOps("v2", Tuning()), search),
            },
            // D: C without the pin, added after the first full run to separate the pin's effect from the
            // rewritten descriptions and search text. Not part of "all"; run it with --configs D.
            "D" => new JsonObject
            {
                ["description"] = "Lab D: 40 store tools, rewritten descriptions, tool search on, search text, no pins",
                ["tools"] = new JsonArray(StoreOps("v2", Tuning(withPins: false)), search),
            },
            _ => throw new ArgumentException($"Unknown label {label}. Use A, B, C or D."),
        };
    }

    private JsonObject StoreOps(string variant, JsonObject? toolConfigs)
    {
        var tool = new JsonObject
        {
            ["type"] = "mcp",
            ["server_label"] = "storeops",
            ["server_url"] = $"{cfg.McpBaseUrl}/{variant}/mcp",
            ["require_approval"] = "never",
        };
        if (cfg.McpConnectionId is { } connection) tool["project_connection_id"] = connection;
        if (toolConfigs is not null) tool["tool_configs"] = toolConfigs;
        return tool;
    }

    private JsonObject Tuning(bool withPins = true)
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(cfg.DataDir, "toolbox-tuning.json")))!;
        var configs = root["tool_configs"]!.DeepClone().AsObject();
        if (withPins) return configs;

        foreach (var name in configs.Select(kv => kv.Key).ToList())
        {
            var entry = configs[name]!.AsObject();
            entry.Remove("pin");
            if (entry.Count == 0) configs.Remove(name);
        }
        return configs;
    }

    private async Task<JsonNode> SendAsync(HttpMethod method, string url, JsonObject body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetAsync(Tokens.Foundry, ct));
        if (cfg.FoundryFeatures is { } features) req.Headers.TryAddWithoutValidation("Foundry-Features", features);

        using var resp = await http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"{method} {url} failed: HTTP {(int)resp.StatusCode} {text}");
        return string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text)!;
    }
}
