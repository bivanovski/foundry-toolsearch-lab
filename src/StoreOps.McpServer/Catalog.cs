using System.Text.Json;
using System.Text.Json.Nodes;

namespace StoreOps.McpServer;

/// <summary>The 40 store operations tools, loaded from catalog.json.</summary>
public sealed class Catalog
{
    private readonly Dictionary<string, JsonObject> _tools;

    private Catalog(Dictionary<string, JsonObject> tools) => _tools = tools;

    public static Catalog Load(string path)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var tools = root["tools"]!.AsArray()
            .Select(t => t!.AsObject())
            .ToDictionary(t => t["name"]!.GetValue<string>(), StringComparer.Ordinal);
        return new Catalog(tools);
    }

    public IEnumerable<string> Names => _tools.Keys;

    public bool Contains(string name) => _tools.ContainsKey(name);

    /// <summary>"v1" = original descriptions, "v2" = rewritten ones.</summary>
    public string Description(string name, string variant) =>
        _tools[name][variant == "v2" ? "v2" : "v1"]!.GetValue<string>();

    /// <summary>JSON schema for the tool's input, built from the compact params list.</summary>
    public JsonElement InputSchema(string name)
    {
        var properties = new JsonObject();
        var requiredNames = new JsonArray();
        foreach (var p in _tools[name]["params"]!.AsArray())
        {
            var parts = p!.AsArray();
            var paramName = parts[0]!.GetValue<string>();
            properties[paramName] = new JsonObject
            {
                ["type"] = parts[1]!.GetValue<string>(),
                ["description"] = parts[2]!.GetValue<string>(),
            };
            requiredNames.Add(paramName);
        }

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = requiredNames,
        };
        return JsonSerializer.SerializeToElement(schema);
    }

    /// <summary>Canned result: the tool's sample data plus the arguments it received.</summary>
    public string SampleResult(string name, IDictionary<string, JsonElement>? arguments)
    {
        var result = new JsonObject
        {
            ["ok"] = true,
            ["tool"] = name,
            ["received"] = arguments is null ? new JsonObject() : JsonSerializer.SerializeToNode(arguments),
            ["data"] = _tools[name]["sample"]?.DeepClone(),
        };
        return result.ToJsonString();
    }
}
