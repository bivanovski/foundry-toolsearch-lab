using System.Globalization;
using Azure.Identity;
using Lab;

// Reports and console output go into the article: one number format everywhere, whatever the machine's region.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

const string Usage = """
    lab: measure Tool Search and Toolboxes in Foundry Agent Service

      lab toolbox create <A|B|C|all>    create toolbox versions (A all visible, B tool search, C tuned)
      lab toolbox show <A|B|C>          print the JSON body a version is created with
      lab toolbox list                  connect to each saved version and list what the model would see
      lab toolbox promote <A|B|C>       make a version the toolbox default

      lab ask <A|B|C> "message"          one conversation, printed step by step (good for screenshots)
      lab smoke                         10 messages x 1 rep x A,B,C = 30 runs, to check setup and cost
      lab bench [options]               the full benchmark, default 30 messages x 3 reps x A,B,C = 270 runs
          --configs A,B,C   --reps 3   --limit N   --only s1,b1   --delay 500
          --reuse-versions  run on the saved versions instead of a fresh one per run (auto-pins build up;
                            use it only to send traffic to one version, e.g. for the toolbox Monitor tab)
      lab summarize <results/run-*.csv> rebuild the report from a results file

    Settings live in lab.env at the repository root. See lab.env.example.
    """;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine(Usage);
    return 0;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
var ct = cts.Token;

try
{
    var cfg = LabConfig.Load();
    var tokens = new Tokens(new DefaultAzureCredential());
    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };

    switch (args[0])
    {
        case "toolbox":
        {
            var admin = new ToolboxAdmin(cfg, tokens, http);
            var sub = args.ElementAtOrDefault(1);
            var label = args.ElementAtOrDefault(2)?.ToUpperInvariant();

            if (sub == "create")
            {
                var labels = label is null or "ALL" ? ToolboxAdmin.Labels : new[] { label };
                foreach (var l in labels)
                {
                    var version = await admin.CreateVersionAsync(l, ct);
                    Console.WriteLine($"Created {cfg.ToolboxName} version {version} for config {l}");
                }
                Console.WriteLine($"Saved to {cfg.StatePath}");
            }
            else if (sub == "show" && label is not null)
            {
                Console.WriteLine(admin.BuildVersion(label).ToJsonString(new() { WriteIndented = true }));
            }
            else if (sub == "list")
            {
                foreach (var (l, version) in cfg.LoadVersions().OrderBy(kv => kv.Key))
                {
                    var mcp = new McpHttpClient(http, cfg.VersionEndpoint(version), c => tokens.GetAsync(Tokens.Foundry, c), cfg.FoundryFeatures);
                    await mcp.InitializeAsync(ct);
                    var tools = await mcp.ListToolsAsync(ct);
                    Console.WriteLine($"{l} (version {version}): {tools.Count} tools listed");
                    foreach (var t in tools) Console.WriteLine($"    {t["name"]}");
                }
            }
            else if (sub == "promote" && label is not null)
            {
                await admin.PromoteAsync(label, ct);
                Console.WriteLine($"Version for {label} is now the default of {cfg.ToolboxName}");
            }
            else
            {
                Console.WriteLine(Usage);
                return 1;
            }
            break;
        }

        case "ask":
        {
            if (args.Length < 3) { Console.WriteLine(Usage); return 1; }
            var bench = new Bench(cfg, tokens, http);
            await bench.AskAsync(args[1].ToUpperInvariant(), args[2], ct);
            break;
        }

        case "smoke":
        case "bench":
        {
            var bench = new Bench(cfg, tokens, http);
            var configs = Option(args, "--configs")?.ToUpperInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries) ?? ToolboxAdmin.Labels;
            var reps = int.Parse(Option(args, "--reps") ?? (args[0] == "smoke" ? "1" : "3"));
            var limit = Option(args, "--limit") is { } lim ? int.Parse(lim) : (args[0] == "smoke" ? 10 : int.MaxValue);
            var only = Option(args, "--only")?.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var delay = int.Parse(Option(args, "--delay") ?? "0");

            var messages = bench.LoadMessages();
            if (only is not null) messages = messages.Where(m => only.Contains(m.Id)).ToList();
            else if (args[0] == "smoke") messages = messages.Where((_, i) => i % 3 == 0).Take(limit).ToList();
            else messages = messages.Take(limit).ToList();

            var reuse = args.Contains("--reuse-versions");
            if (reuse) Console.WriteLine("--reuse-versions: running on saved versions. Auto-pins will build up; don't compare these numbers with fresh-version runs.\n");
            var results = await bench.RunAsync(configs, reps, messages, delay, ct, reuse);
            var report = Report.Build(results, cfg);
            var reportPath = Path.Combine(cfg.ResultsDir, $"report-{DateTime.Now:yyyyMMdd-HHmmss}.md");
            await File.WriteAllTextAsync(reportPath, report, ct);
            Console.WriteLine("\n" + report);
            Console.WriteLine($"Report saved to {reportPath}");
            break;
        }

        case "summarize":
        {
            if (args.Length < 2) { Console.WriteLine(Usage); return 1; }
            var results = Csv.Read(args[1]);
            Console.WriteLine(Report.Build(results, cfg));
            break;
        }

        default:
            Console.WriteLine(Usage);
            return 1;
    }
    return 0;
}
catch (OperationCanceledException)
{
    Console.WriteLine("Cancelled. Results written so far are in the results folder.");
    return 2;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}

static string? Option(string[] args, string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
