using System.Globalization;
using System.Text;

namespace Lab;

/// <summary>Turns run results into the numbers the article needs.</summary>
public static class Report
{
    public static string Build(IReadOnlyList<RunResult> results, LabConfig cfg)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        var labels = results.Select(r => r.Label).Distinct().OrderBy(l => l).ToList();

        sb.AppendLine("## Results by configuration\n");
        sb.AppendLine("| Metric | " + string.Join(" | ", labels.Select(Name)) + " |");
        sb.AppendLine("| --- |" + string.Concat(labels.Select(_ => " --- |")));

        void Row(string metric, Func<List<RunResult>, string> value) =>
            sb.AppendLine($"| {metric} | " + string.Join(" | ", labels.Select(l => value(results.Where(r => r.Label == l).ToList()))) + " |");

        static List<RunResult> Ok(List<RunResult> rs) => rs.Where(r => r.Error.Length == 0 && r.ModelCalls > 0).ToList();

        Row("Runs (errors)", rs => $"{rs.Count} ({rs.Count(r => r.Error.Length > 0)})");
        Row("Tools listed to the model", rs => Ok(rs) is { Count: > 0 } ok ? ok.Average(r => r.ListedTools).ToString("0.#", inv) : "-");
        Row("Input tokens per request, average", rs => Avg(Ok(rs), r => r.InputTokens));
        Row("Input tokens on the first model call, average", rs => Avg(Ok(rs), r => r.FirstCallInputTokens));
        Row("Output tokens per request, average", rs => Avg(Ok(rs), r => r.OutputTokens));
        Row("Wrong first tool", rs => Ok(rs) is var ok ? $"{ok.Count(r => !r.FirstCorrect)} of {ok.Count} ({Pct(ok.Count(r => !r.FirstCorrect), ok.Count)})" : "-");
        Row("Expected tool never called", rs => Ok(rs) is var ok ? $"{ok.Count(r => !r.ExpectedCalled)} of {ok.Count}" : "-");
        Row("Answered without any tool", rs => Ok(rs) is var ok ? $"{ok.Count(r => r.FirstTool == "(none)")}" : "-");
        Row("Model calls per request, average", rs => Ok(rs) is { Count: > 0 } ok ? ok.Average(r => r.ModelCalls).ToString("0.00", inv) : "-");
        Row("Response time, median", rs => Ok(rs) is { Count: > 0 } ok ? $"{Median(ok.Select(r => r.DurationMs)) / 1000.0:0.00} s" : "-");
        Row("Response time, 90th percentile", rs => Ok(rs) is { Count: > 0 } ok ? $"{Percentile(ok.Select(r => r.DurationMs), 0.9) / 1000.0:0.00} s" : "-");

        if (cfg.PriceInPer1M is { } pin && cfg.PriceOutPer1M is { } pout)
        {
            Row("Cost per 1,000 requests", rs => Ok(rs) is { Count: > 0 } ok
                ? (1000 * (ok.Average(r => r.InputTokens) * pin + ok.Average(r => r.OutputTokens) * pout) / 1_000_000).ToString("0.00", inv)
                : "-");
        }

        sb.AppendLine($"\nModel: {cfg.Model}. Total tokens in this run: {results.Sum(r => r.InputTokens):N0} input, {results.Sum(r => r.OutputTokens):N0} output.");

        var a = results.Where(r => r.Label == "A" && r.Error.Length == 0 && r.ModelCalls > 0).ToList();
        var b = results.Where(r => r.Label == "B" && r.Error.Length == 0 && r.ModelCalls > 0).ToList();
        if (a.Count > 0 && b.Count > 0)
        {
            var defs = a.Average(r => r.FirstCallInputTokens) - b.Average(r => r.FirstCallInputTokens);
            sb.AppendLine($"Estimated cost of listing all 40 definitions: about {defs:0} extra input tokens on every model call (A first call minus B first call).");
        }

        sb.AppendLine("\n## Wrong first tool, by message\n");
        sb.AppendLine("| Message | Config | Expected | First tool | Searched for |");
        sb.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var r in results.Where(r => r.Error.Length == 0 && r.ModelCalls > 0 && !r.FirstCorrect).OrderBy(r => r.MessageId).ThenBy(r => r.Label))
            sb.AppendLine($"| {r.MessageId} (rep {r.Rep}) | {r.Label} | {r.Expected.Replace("|", ", ")} | {r.FirstTool} | {r.SearchQueries.Replace("|", " / ")} |");

        var errors = results.Where(r => r.Error.Length > 0).ToList();
        if (errors.Count > 0)
        {
            sb.AppendLine("\n## Errors\n");
            foreach (var r in errors) sb.AppendLine($"- {r.Label} {r.MessageId} rep {r.Rep}: {r.Error}");
        }
        return sb.ToString();
    }

    private static string Name(string label) => label switch
    {
        "A" => "A. All 40 visible",
        "B" => "B. Tool search, default",
        "C" => "C. Tool search, tuned",
        "D" => "D. Tuned, no pin",
        _ => label,
    };

    private static string Avg(List<RunResult> rs, Func<RunResult, int> f) =>
        rs.Count == 0 ? "-" : rs.Average(f).ToString("N0", CultureInfo.InvariantCulture);

    private static string Pct(int n, int d) => d == 0 ? "-" : $"{100.0 * n / d:0}%";

    private static double Median(IEnumerable<long> values) => Percentile(values, 0.5);

    private static double Percentile(IEnumerable<long> values, double p)
    {
        var sorted = values.OrderBy(v => v).ToList();
        if (sorted.Count == 0) return 0;
        var pos = (sorted.Count - 1) * p;
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }
}
