using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Lab;

public sealed class McpCallException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>
/// A minimal MCP client over streamable HTTP: initialize, tools/list, tools/call.
/// Handles both plain JSON and server-sent-event responses, which the toolbox endpoint uses.
/// </summary>
public sealed class McpHttpClient(HttpClient http, string endpoint, Func<CancellationToken, Task<string>> getToken, string? foundryFeatures)
{
    // The toolbox endpoint rejects 2025-03-26 (supports 2025-11-25 and 2026-07-28, November 2026).
    private const string RequestedProtocolVersion = "2025-11-25";
    private string? _protocolVersion;   // negotiated in initialize, sent as MCP-Protocol-Version afterwards
    private string? _sessionId;
    private int _nextId;

    public async Task InitializeAsync(CancellationToken ct)
    {
        var result = await RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = RequestedProtocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "toolsearch-lab", ["version"] = "1.0.0" },
        }, ct);
        _protocolVersion = result["protocolVersion"]?.ToString() ?? RequestedProtocolVersion;

        var note = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" };
        using var resp = await SendAsync(note, ct);
    }

    public async Task<List<JsonObject>> ListToolsAsync(CancellationToken ct)
    {
        var all = new List<JsonObject>();
        string? cursor = null;
        do
        {
            var p = new JsonObject();
            if (cursor is not null) p["cursor"] = cursor;
            var result = await RequestAsync("tools/list", p, ct);
            foreach (var tool in result["tools"]?.AsArray() ?? new JsonArray())
                all.Add(tool!.DeepClone().AsObject());
            cursor = result["nextCursor"]?.ToString();
        }
        while (!string.IsNullOrEmpty(cursor));
        return all;
    }

    public async Task<(string Text, bool IsError)> CallToolAsync(string name, JsonObject arguments, CancellationToken ct)
    {
        var result = await RequestAsync("tools/call", new JsonObject
        {
            ["name"] = name,
            ["arguments"] = arguments.DeepClone(),
        }, ct);

        var text = new StringBuilder();
        foreach (var item in result["content"]?.AsArray() ?? new JsonArray())
        {
            if (item?["type"]?.ToString() == "text") text.AppendLine(item["text"]?.ToString());
            else if (item is not null) text.AppendLine(item.ToJsonString());
        }
        if (text.Length == 0 && result["structuredContent"] is JsonNode structured) text.Append(structured.ToJsonString());

        var isError = result["isError"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        return (text.ToString().Trim(), isError);
    }

    private async Task<JsonNode> RequestAsync(string method, JsonObject parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextId);
        var payload = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        };

        using var resp = await SendAsync(payload, ct);
        if (resp.Headers.TryGetValues("Mcp-Session-Id", out var values)) _sessionId = values.FirstOrDefault();

        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new McpCallException((int)resp.StatusCode, $"{method}: HTTP {(int)resp.StatusCode} {Shorten(body)}");

        var isSse = resp.Content.Headers.ContentType?.MediaType == "text/event-stream";
        var message = isSse ? FindSseMessage(body, id) : JsonNode.Parse(body);
        if (message is null) throw new McpCallException(0, $"{method}: empty response");

        if (message["error"] is JsonNode error)
        {
            var code = error["code"] is JsonValue cv && cv.TryGetValue<int>(out var c) ? c : 0;
            throw new McpCallException(code, $"{method}: {error["message"]?.ToString() ?? error.ToJsonString()}");
        }
        return message["result"] ?? new JsonObject();
    }

    private async Task<HttpResponseMessage> SendAsync(JsonObject payload, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(ct));
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/event-stream");
        if (_sessionId is not null) req.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);
        if (_protocolVersion is not null) req.Headers.TryAddWithoutValidation("MCP-Protocol-Version", _protocolVersion);
        if (foundryFeatures is not null) req.Headers.TryAddWithoutValidation("Foundry-Features", foundryFeatures);
        return await http.SendAsync(req, ct);
    }

    private static JsonNode? FindSseMessage(string body, int id)
    {
        JsonNode? last = null;
        var data = new StringBuilder();

        void Flush()
        {
            if (data.Length == 0) return;
            try
            {
                var node = JsonNode.Parse(data.ToString());
                if (node?["id"]?.ToString() == id.ToString()) last = node;
                else if (last is null && node?["result"] is not null) last = node;
            }
            catch (System.Text.Json.JsonException) { }
            data.Clear();
        }

        foreach (var raw in body.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) { Flush(); continue; }
            if (line.StartsWith("data:")) data.Append(line[5..].TrimStart());
        }
        Flush();
        return last;
    }

    private static string Shorten(string s) => s.Length > 400 ? s[..400] + "..." : s;
}
