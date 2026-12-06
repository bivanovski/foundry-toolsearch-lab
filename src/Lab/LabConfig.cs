using System.Globalization;
using System.Text.Json.Nodes;
using Azure.Core;

namespace Lab;

/// <summary>Settings from lab.env (repo root) or environment variables.</summary>
public sealed class LabConfig
{
    public string RepoRoot { get; }

    private LabConfig(string repoRoot) => RepoRoot = repoRoot;

    public static LabConfig Load()
    {
        var root = FindRepoRoot();
        LoadEnvFile(Path.Combine(root, "lab.env"));
        return new LabConfig(root);
    }

    // Foundry project endpoint: https://<account>.services.ai.azure.com/api/projects/<project>
    public string ProjectEndpoint => Required("LAB_PROJECT_ENDPOINT").TrimEnd('/');

    // Resource endpoint for model calls: https://<account>.services.ai.azure.com or https://<account>.openai.azure.com
    public string OpenAiEndpoint => Required("LAB_OPENAI_ENDPOINT").TrimEnd('/');
    public string? OpenAiKey => Optional("LAB_OPENAI_KEY");
    public string Model => Required("LAB_MODEL");

    // Public base URL of the storeops MCP server, for example https://storeops.<id>.<region>.azurecontainerapps.io
    public string McpBaseUrl => Required("LAB_MCP_BASE_URL").TrimEnd('/');
    public string? McpConnectionId => Optional("LAB_MCP_CONNECTION_ID");

    public string ToolboxName => Optional("LAB_TOOLBOX_NAME") ?? "support-desk-tools";
    public string? FoundryFeatures => Optional("LAB_FOUNDRY_FEATURES");

    public double? PriceInPer1M => Number("LAB_PRICE_IN_PER_1M");
    public double? PriceOutPer1M => Number("LAB_PRICE_OUT_PER_1M");

    public string DataDir => Path.Combine(RepoRoot, "data");
    public string ResultsDir => Directory.CreateDirectory(Path.Combine(RepoRoot, "results")).FullName;
    public string StatePath => Path.Combine(Directory.CreateDirectory(Path.Combine(RepoRoot, ".lab")).FullName, "toolbox-versions.json");

    public string VersionEndpoint(string version) =>
        $"{ProjectEndpoint}/toolboxes/{ToolboxName}/versions/{version}/mcp?api-version=v1";

    public Dictionary<string, string> LoadVersions()
    {
        if (!File.Exists(StatePath)) return new();
        var node = JsonNode.Parse(File.ReadAllText(StatePath))!.AsObject();
        return node.ToDictionary(kv => kv.Key, kv => kv.Value!.ToString());
    }

    public void SaveVersion(string label, string version)
    {
        var versions = LoadVersions();
        versions[label] = version;
        var node = new JsonObject();
        foreach (var (k, v) in versions.OrderBy(kv => kv.Key)) node[k] = v;
        File.WriteAllText(StatePath, node.ToJsonString(new() { WriteIndented = true }));
    }

    private static string Required(string key) =>
        Optional(key) ?? throw new InvalidOperationException($"Missing setting {key}. Add it to lab.env (see lab.env.example).");

    private static string? Optional(string key) =>
        Environment.GetEnvironmentVariable(key) is { Length: > 0 } value ? value.Trim() : null;

    private static double? Number(string key) =>
        double.TryParse(Optional(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static string FindRepoRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "data", "catalog.json"))) return dir.FullName;
                dir = dir.Parent;
            }
        }
        throw new InvalidOperationException("Run the lab from inside the repository (data/catalog.json not found).");
    }

    private static void LoadEnvFile(string path)
    {
        if (!File.Exists(path)) return;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim().Trim('"');
            if (Environment.GetEnvironmentVariable(key) is null) Environment.SetEnvironmentVariable(key, value);
        }
    }
}

/// <summary>Caches Entra ID tokens per scope.</summary>
public sealed class Tokens(TokenCredential credential)
{
    public const string Foundry = "https://ai.azure.com/.default";
    public const string CognitiveServices = "https://cognitiveservices.azure.com/.default";

    private readonly Dictionary<string, AccessToken> _cache = new();
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<string> GetAsync(string scope, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_cache.TryGetValue(scope, out var cached) && cached.ExpiresOn > DateTimeOffset.UtcNow.AddMinutes(5))
                return cached.Token;
            var token = await credential.GetTokenAsync(new TokenRequestContext([scope]), ct);
            _cache[scope] = token;
            return token.Token;
        }
        finally
        {
            _lock.Release();
        }
    }
}
