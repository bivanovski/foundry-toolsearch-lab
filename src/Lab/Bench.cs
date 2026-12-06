using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Lab;

public sealed record TestMessage(string Id, string Text, string[] Expected);

public sealed record RunResult(
    string Label, string MessageId, int Rep, string Expected,
    string FirstTool, bool FirstCorrect, bool ExpectedCalled,
    string ToolsCalled, string SearchQueries,
    int ModelCalls, int InputTokens, int OutputTokens, int FirstCallInputTokens,
    int ListedTools, long DurationMs, string Answer, string Error, string ToolboxVersion = "");

/// <summary>
/// Plays the order agent against one toolbox version: list the tools, give them to the model,
/// execute whatever it calls through the toolbox, repeat until it answers. Same loop a hosted
/// agent runs, with every token and every tool call recorded.
/// </summary>
public sealed partial class Bench(LabConfig cfg, Tokens tokens, HttpClient http)
{
    private const int MaxModelCalls = 8;
    private const int MaxToolResultChars = 6000;

    private readonly ChatModel _model = new(http, cfg, tokens);
    private readonly ToolboxAdmin _admin = new(cfg, tokens, http);
    private readonly string _instructions = File.ReadAllText(Path.Combine(cfg.DataDir, "instructions.md"));

    public List<TestMessage> LoadMessages()
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(cfg.DataDir, "messages.json")))!;
        return root["messages"]!.AsArray().Select(m => new TestMessage(
            m!["id"]!.ToString(),
            m["text"]!.ToString(),
            m["expected"]!.AsArray().Select(e => e!.ToString()).ToArray())).ToList();
    }

    public async Task<List<RunResult>> RunAsync(IReadOnlyList<string> labels, int reps, IReadOnlyList<TestMessage> messages, int delayMs, CancellationToken ct, bool reuseVersions = false)
    {
        var versions = cfg.LoadVersions();
        foreach (var label in labels)
            if (!versions.ContainsKey(label))
                throw new InvalidOperationException($"No toolbox version saved for {label}. Run: lab toolbox create {label}");

        var csvPath = Path.Combine(cfg.ResultsDir, $"run-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        await File.WriteAllTextAsync(csvPath, Csv.Header + "\n", ct);
        Console.WriteLine($"Writing {csvPath}");
        Console.WriteLine($"{labels.Count} configs x {messages.Count} messages x {reps} reps = {labels.Count * messages.Count * reps} runs, model {cfg.Model}\n");

        var results = new List<RunResult>();
        for (var rep = 1; rep <= reps; rep++)
        {
            foreach (var message in messages)
            {
                // Configs interleaved per message so time-of-day effects hit all three evenly.
                foreach (var label in labels)
                {
                    var r = reuseVersions
                        ? await RunOneAsync(label, versions[label], message, rep, verbose: false, ct)
                        : await RunFreshAsync(label, versions[label], message, rep, verbose: false, ct);
                    results.Add(r);
                    await File.AppendAllTextAsync(csvPath, Csv.Row(r) + "\n", ct);
                    Console.WriteLine(
                        $"  [{label}] {message.Id,-3} rep {rep}  first={r.FirstTool,-28} {(r.FirstCorrect ? "ok   " : "WRONG")}" +
                        $"  in={r.InputTokens,6}  calls={r.ModelCalls}  {r.DurationMs / 1000.0,5:0.0}s{(r.Error.Length > 0 ? "  ERROR " + r.Error : "")}");
                    if (delayMs > 0) await Task.Delay(delayMs, ct);
                }
            }
        }
        return results;
    }

    public Task<RunResult> AskAsync(string label, string text, CancellationToken ct)
    {
        var versions = cfg.LoadVersions();
        if (!versions.TryGetValue(label, out var version))
            throw new InvalidOperationException($"No toolbox version saved for {label}. Run: lab toolbox create {label}");
        return RunFreshAsync(label, version, new TestMessage("ask", text, []), 1, verbose: true, ct);
    }

    /// <summary>
    /// B and C run on a version created just for this run, so auto-pins from earlier runs can't leak in.
    /// A has no tool search, lists all 40 tools anyway, and runs on its saved version.
    /// </summary>
    private async Task<RunResult> RunFreshAsync(string label, string savedVersion, TestMessage message, int rep, bool verbose, CancellationToken ct)
    {
        var version = savedVersion;
        if (ToolboxAdmin.UsesToolSearch(label))
        {
            try { version = await _admin.PostVersionAsync(label, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Failed(label, message, rep, $"toolbox version create: {ex.Message}");
            }
        }
        return await RunOneAsync(label, version, message, rep, verbose, ct);
    }

    private async Task<RunResult> RunOneAsync(string label, string version, TestMessage message, int rep, bool verbose, CancellationToken ct)
    {
        var mcp = new McpHttpClient(http, cfg.VersionEndpoint(version), c => tokens.GetAsync(Tokens.Foundry, c), cfg.FoundryFeatures);

        // Agent start-up: connect and list tools. Not timed, same as a hosted agent starting a session.
        List<JsonObject> listed;
        try
        {
            await mcp.InitializeAsync(ct);
            listed = await mcp.ListToolsAsync(ct);
        }
        catch (Exception ex)
        {
            return Failed(label, message, rep, $"toolbox: {ex.Message}") with { ToolboxVersion = version };
        }

        var (tools, nameMap) = ToModelTools(listed);
        if (verbose)
        {
            Console.WriteLine($"Toolbox {label} (version {version}) lists {listed.Count} tools to the model:");
            foreach (var t in listed) Console.WriteLine($"  - {t["name"]}");
            Console.WriteLine();
        }

        var messages = new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = _instructions },
            new JsonObject { ["role"] = "user", ["content"] = message.Text });

        var called = new List<string>();
        var queries = new List<string>();
        int modelCalls = 0, inputTokens = 0, outputTokens = 0, firstCallInput = 0;
        string answer = "", error = "";

        var sw = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                if (modelCalls >= MaxModelCalls) { error = "max model calls reached"; break; }

                var turn = await _model.CompleteAsync(messages, tools, ct);
                modelCalls++;
                inputTokens += turn.InputTokens;
                outputTokens += turn.OutputTokens;
                if (modelCalls == 1) firstCallInput = turn.InputTokens;

                if (turn.ToolCalls.Count == 0)
                {
                    answer = turn.Content ?? "";
                    break;
                }

                messages.Add(ChatModel.AssistantMessage(turn));

                foreach (var call in turn.ToolCalls)
                {
                    var original = nameMap.TryGetValue(call.Name, out var o) ? o : call.Name;
                    var args = ParseArgs(call.Arguments);
                    var shortName = Short(original);

                    if (shortName == "tool_search")
                    {
                        var q = args["query"]?.ToString() ?? args.ToJsonString();
                        queries.Add(q);
                        if (verbose) Console.WriteLine($"  tool_search  \"{q}\"");
                    }
                    else if (shortName == "call_tool")
                    {
                        var target = Short(CallToolTarget(args));
                        called.Add(target);
                        if (verbose) Console.WriteLine($"  call_tool    {target}  {args.ToJsonString()}");
                    }
                    else
                    {
                        called.Add(shortName);
                        if (verbose) Console.WriteLine($"  direct call  {shortName}  {args.ToJsonString()}");
                    }

                    string resultText;
                    try
                    {
                        var (text, isError) = await mcp.CallToolAsync(original, args, ct);
                        resultText = isError ? $"Tool error: {text}" : text;
                    }
                    catch (McpCallException ex)
                    {
                        resultText = $"Tool error: {ex.Message}";
                        if (error.Length == 0) error = ex.Message;
                    }

                    if (verbose && shortName == "tool_search") Console.WriteLine($"               returned: {SearchResultNames(resultText)}");
                    if (resultText.Length > MaxToolResultChars) resultText = resultText[..MaxToolResultChars];

                    messages.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = call.Id,
                        ["content"] = resultText,
                    });
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ex.Message;
        }
        sw.Stop();

        var first = called.FirstOrDefault() ?? "(none)";
        var result = new RunResult(
            label, message.Id, rep, string.Join('|', message.Expected),
            first,
            message.Expected.Contains(first),
            called.Any(c => message.Expected.Contains(c)),
            string.Join('|', called), string.Join('|', queries),
            modelCalls, inputTokens, outputTokens, firstCallInput,
            listed.Count, sw.ElapsedMilliseconds, answer, error, version);

        if (verbose)
        {
            Console.WriteLine($"\nAnswer: {answer}");
            Console.WriteLine($"\nModel calls {modelCalls}, input tokens {inputTokens} (first call {firstCallInput}), output tokens {outputTokens}, {sw.ElapsedMilliseconds} ms");
            if (error.Length > 0) Console.WriteLine($"Error: {error}");
        }
        return result;
    }

    /// <summary>MCP tool list to chat-completions function tools. Names like "storeops.get_order_status" aren't valid function names, so they're mapped.</summary>
    private static (JsonArray Tools, Dictionary<string, string> NameMap) ToModelTools(List<JsonObject> listed)
    {
        var tools = new JsonArray();
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var t in listed)
        {
            var original = t["name"]!.ToString();
            var safe = InvalidName().Replace(original, "_");
            if (safe.Length > 64) safe = safe[..64];
            while (map.ContainsKey(safe)) safe = safe[..Math.Min(safe.Length, 60)] + "_" + map.Count;
            map[safe] = original;

            var schema = t["inputSchema"]?.DeepClone() as JsonObject ?? new JsonObject();
            schema.Remove("$schema");
            schema["type"] ??= "object";
            schema["properties"] ??= new JsonObject();

            tools.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = safe,
                    ["description"] = t["description"]?.ToString() ?? "",
                    ["parameters"] = schema,
                },
            });
        }
        return (tools, map);
    }

    private static string CallToolTarget(JsonObject args)
    {
        foreach (var key in new[] { "name", "tool_name", "tool", "toolName" })
            if (args[key] is JsonValue v && v.ToString() is { Length: > 0 } s) return s;
        return "(unknown)";
    }

    // The toolbox lists MCP tools as "<server_label>___<tool>" (seen November 2026), e.g. storeops___get_order_status.
    // Catalog names only use single underscores, so cutting at the last "___" is safe. "." is kept as a fallback.
    private static string Short(string name)
    {
        var i = name.LastIndexOf("___", StringComparison.Ordinal);
        if (i >= 0) return name[(i + 3)..];
        var dot = name.LastIndexOf('.');
        return dot >= 0 ? name[(dot + 1)..] : name;
    }

    private static JsonObject ParseArgs(string json)
    {
        try { return JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? new JsonObject(); }
        catch (System.Text.Json.JsonException) { return new JsonObject(); }
    }

    private static string SearchResultNames(string text)
    {
        var names = ToolNameInResult().Matches(text).Select(m => Short(m.Groups[1].Value)).Distinct().ToList();
        return names.Count > 0 ? string.Join(", ", names) : (text.Length > 300 ? text[..300] + "..." : text);
    }

    private static RunResult Failed(string label, TestMessage m, int rep, string error) =>
        new(label, m.Id, rep, string.Join('|', m.Expected), "(none)", false, false, "", "", 0, 0, 0, 0, 0, 0, "", error);

    [GeneratedRegex("[^A-Za-z0-9_-]")]
    private static partial Regex InvalidName();

    [GeneratedRegex("\"name\"\\s*:\\s*\"([^\"]+)\"")]
    private static partial Regex ToolNameInResult();
}

public static class Csv
{
    public const string Header =
        "label,message_id,rep,expected,first_tool,first_correct,expected_called,tools_called,search_queries," +
        "model_calls,input_tokens,output_tokens,first_call_input_tokens,listed_tools,duration_ms,answer,error,toolbox_version";

    public static string Row(RunResult r) => string.Join(',',
        Esc(r.Label), Esc(r.MessageId), r.Rep, Esc(r.Expected), Esc(r.FirstTool),
        r.FirstCorrect ? "1" : "0", r.ExpectedCalled ? "1" : "0",
        Esc(r.ToolsCalled), Esc(r.SearchQueries),
        r.ModelCalls, r.InputTokens, r.OutputTokens, r.FirstCallInputTokens, r.ListedTools, r.DurationMs,
        Esc(r.Answer), Esc(r.Error), Esc(r.ToolboxVersion));

    public static List<RunResult> Read(string path)
    {
        var rows = new List<RunResult>();
        foreach (var f in ParseFile(File.ReadAllText(path)).Skip(1))
        {
            if (f.Count < 17) continue;
            int I(int i) => int.Parse(f[i], CultureInfo.InvariantCulture);
            rows.Add(new RunResult(f[0], f[1], I(2), f[3], f[4], f[5] == "1", f[6] == "1", f[7], f[8],
                I(9), I(10), I(11), I(12), I(13), long.Parse(f[14], CultureInfo.InvariantCulture), f[15], f[16],
                f.Count > 17 ? f[17] : ""));   // older CSVs have no toolbox_version column
        }
        return rows;
    }

    private static string Esc(string s)
    {
        s = s.Replace("\r", " ").Replace("\n", " ");
        return s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    private static IEnumerable<List<string>> ParseFile(string text)
    {
        var fields = new List<string>();
        var cur = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cur.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cur.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(cur.ToString()); cur.Clear(); }
            else if (c == '\n')
            {
                fields.Add(cur.ToString()); cur.Clear();
                yield return fields;
                fields = new List<string>();
            }
            else if (c != '\r') cur.Append(c);
        }
        if (cur.Length > 0 || fields.Count > 0) { fields.Add(cur.ToString()); yield return fields; }
    }
}
