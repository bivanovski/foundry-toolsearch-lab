using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Lab;

public sealed record ToolCall(string Id, string Name, string Arguments);

public sealed record ChatTurn(string? Content, IReadOnlyList<ToolCall> ToolCalls, int InputTokens, int OutputTokens);

/// <summary>Chat completions against the Azure OpenAI v1 API, with token usage from every call.</summary>
public sealed class ChatModel(HttpClient http, LabConfig cfg, Tokens tokens)
{
    private bool _sendParallelFlag = true;

    public async Task<ChatTurn> CompleteAsync(JsonArray messages, JsonArray tools, CancellationToken ct)
    {
        var url = $"{cfg.OpenAiEndpoint}/openai/v1/chat/completions";

        for (var attempt = 0; ; attempt++)
        {
            var body = new JsonObject
            {
                ["model"] = cfg.Model,
                ["messages"] = messages.DeepClone(),
            };
            if (tools.Count > 0)
            {
                body["tools"] = tools.DeepClone();
                body["tool_choice"] = "auto";
                // One tool call per model turn, so "first tool called" means one thing.
                if (_sendParallelFlag) body["parallel_tool_calls"] = false;
            }

            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            if (cfg.OpenAiKey is { } key) req.Headers.TryAddWithoutValidation("api-key", key);
            else req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetAsync(Tokens.CognitiveServices, ct));

            using var resp = await http.SendAsync(req, ct);
            var text = await resp.Content.ReadAsStringAsync(ct);

            if (resp.StatusCode == HttpStatusCode.BadRequest && _sendParallelFlag && text.Contains("parallel_tool_calls"))
            {
                _sendParallelFlag = false; // some models reject the flag
                continue;
            }

            if ((resp.StatusCode == HttpStatusCode.TooManyRequests || (int)resp.StatusCode >= 500) && attempt < 6)
            {
                var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Min(60, 2 << attempt));
                Console.WriteLine($"    model {(int)resp.StatusCode}, retrying in {wait.TotalSeconds:0}s");
                await Task.Delay(wait, ct);
                continue;
            }

            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"Model call failed: HTTP {(int)resp.StatusCode} {(text.Length > 600 ? text[..600] : text)}");

            return Parse(text);
        }
    }

    private static ChatTurn Parse(string text)
    {
        var json = JsonNode.Parse(text)!;
        var message = json["choices"]![0]!["message"]!;

        var calls = new List<ToolCall>();
        foreach (var call in message["tool_calls"]?.AsArray() ?? new JsonArray())
        {
            calls.Add(new ToolCall(
                call!["id"]!.ToString(),
                call["function"]!["name"]!.ToString(),
                call["function"]!["arguments"]?.ToString() ?? "{}"));
        }

        var usage = json["usage"];
        return new ChatTurn(
            message["content"]?.ToString(),
            calls,
            Int(usage?["prompt_tokens"]),
            Int(usage?["completion_tokens"]));
    }

    private static int Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;

    /// <summary>The assistant message to send back on the next turn.</summary>
    public static JsonObject AssistantMessage(ChatTurn turn)
    {
        var msg = new JsonObject { ["role"] = "assistant", ["content"] = turn.Content };
        if (turn.ToolCalls.Count > 0)
        {
            var arr = new JsonArray();
            foreach (var c in turn.ToolCalls)
            {
                arr.Add(new JsonObject
                {
                    ["id"] = c.Id,
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments },
                });
            }
            msg["tool_calls"] = arr;
        }
        return msg;
    }
}
