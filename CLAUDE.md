# CLAUDE.md

Context for Claude Code working in this repository.

## What this is

A measurement lab for an article by Bojan Ivanovski (Microsoft MVP, Foundry): "Tool governance at scale: Tool Search and Toolboxes in Foundry Agent Service". The numbers this lab produces go straight into the article, so correctness of the measurement matters more than features.

Four toolbox versions are compared on the same 30 messages (D was added after the first full run):
- A: 40 tools visible, original (v1) descriptions
- B: tool search on, v1 descriptions
- C: tool search on, rewritten (v2) descriptions, pins and additional_search_text from data/toolbox-tuning.json
- D: C without the pins

## Layout

- `data/` is the experiment. catalog.json (40 tools), messages.json (30 messages with expected tools), instructions.md (agent instructions), toolbox-tuning.json (version C config).
- `src/StoreOps.McpServer` serves the catalog over MCP. Route `/{variant}/mcp`, variant v1 or v2. Uses the ModelContextProtocol.AspNetCore package (prerelease, floating version).
- `src/Lab` is the CLI. Only dependency is Azure.Identity: MCP (McpHttpClient.cs) and the model (ChatModel.cs, Azure OpenAI v1 chat completions) are called over plain HTTP so token usage is exact. Bench.cs runs the agent loop, Report.cs builds the markdown report.
- `src/OrderAgent` is the hosted-agent version (Microsoft Agent Framework, AddFoundryToolboxes). Not used by the benchmark.

## Commands

```
dotnet build
dotnet run --project src/StoreOps.McpServer --urls http://localhost:5080
dotnet run --project src/Lab -- toolbox create all | list | show C | promote C
dotnet run --project src/Lab -- ask B "message"
dotnet run --project src/Lab -- smoke
dotnet run --project src/Lab -- bench [--configs A,B,C] [--reps 3] [--only s1,b1] [--delay 500]
dotnet run --project src/Lab -- summarize results/run-*.csv
```

Settings: lab.env at the repo root (copy from lab.env.example). Toolbox version numbers: .lab/toolbox-versions.json.

## Status when this was written (21 November 2026)

- Written without access to NuGet or Azure, so nothing has been compiled or run yet. All .cs files pass a syntax parse.
- Most likely to need fixes on first build: StoreOps.McpServer (MCP C# SDK handler API names: WithListToolsHandler, WithCallToolHandler, Tool, TextContentBlock, Implementation, MapMcp route pattern) and OrderAgent (beta Foundry packages: AsAIAgent, AddFoundryResponses, AddFoundryToolboxes, MapFoundryResponses).
- Unverified assumptions about the toolbox endpoint: the argument key `call_tool` uses for the target tool name (CallToolTarget in Bench.cs checks name, tool_name, tool, toolName), whether a Foundry-Features header is needed, and whether an MCP entry without project_connection_id is accepted.

## Update, 22 November 2026

- Everything builds with the .NET 10.0.404 SDK. Pinned: ModelContextProtocol.AspNetCore 2.4.0, Azure.AI.Projects 3.0.0-beta.5, Microsoft.Agents.AI.Foundry.Hosting 1.28.0-preview.261106.1.
- Toolbox versions A=1, B=2, C=3 were created without a Foundry-Features header and without project_connection_id. `toolbox list` shows 40 / 2 / 3 tools as expected.
- The toolbox MCP endpoint needs protocol version 2025-11-25 or 2026-07-28, and it names MCP tools `storeops___<tool>`. McpHttpClient and Bench.Short handle both.
- `call_tool` names the target with the key `name`, value prefixed: `{"name":"storeops___update_shipping_address","arguments":{...}}`. CallToolTarget already checks `name`.
- `ask` verified on A, B and C (gpt-5-mini, 53K TPM deployment in project toolsearch-lab).
- Smoke run results/run-20261122-005250.csv: B and C are contaminated by auto-pinning (listed_tools grew 3 → 7 and 3 → 8; the ask tests had already pinned tools). Don't use its B/C numbers in the article.
- Auto-pinning: one call pins a tool; pins are kept per toolbox version, and a fresh version starts with none. Not documented, no off switch. Probe leftovers: support-desk-tools version 4 (B config) and toolbox lab-pin-probe version 1.
- Number formatting is forced to InvariantCulture in Program.cs (the Mac's region gave "4,76 s").
- Fix for auto-pinning, the user's decision: bench/smoke/ask create a fresh B or C version before every B and C run (Bench.RunFreshAsync, ToolboxAdmin.PostVersionAsync). A stays on its saved version. Fresh versions aren't saved to .lab/toolbox-versions.json; the CSV has a toolbox_version column. Verified on results/run-20261122-010050.csv: listed_tools always 40/2/3.
- Results from before this fix (run-20261122-005250.csv) aren't comparable for B and C.
- Clean smoke run-20261122-011014.csv (1 rep): C picked the wrong first tool 5/10, every time the pinned get_order_status (r4 didn't search at all). instructions.md doesn't ask for an order lookup first, so it looks like pin bias. The canned "shipped" status then pulls cancel/redelivery messages toward returns (C o4: 8 calls, 24.5K tokens). Needs the 3-rep bench to confirm.
- First full run: results/run-20261122-011702.csv, report-20261122-015424.md (270 runs, 1 error: C b1 r1 hit the model-call cap). Isolation verified: listed_tools always 40/2/3, 180 unique B/C versions. The experiment is frozen from here (see Rules).
  - Wrong first tool: A 5/90, B 17/90, C 26/89. All 27 of C's wrong first tools are the pinned get_order_status, and 25 of those came after a tool_search. B's are mostly get_order_details ("look up the order first"), plus 4 runs with no tool at all.
  - Input tokens per request: A 4,091, B 3,499, C 4,777. First call: 1,744 / 434 / 497. Model calls: 2.26 / 3.42 / 3.45.
- Version D (C without the pin) added 5 December 2026: ToolboxAdmin "D", `toolbox create D`, `bench --configs D`. Run results/run-20261205-235056.csv (90 runs, 0 errors, all fresh versions, listed_tools always 2). Wrong first tool 8/90 (9%), expected never called 5/90, input tokens per request 4,525, first call 434, model calls 3.22, median 6.69 s. get_order_status came first in 4 D runs against 29 of C's 89, so the pin explains C's result.
- Auto-pins age out: B version 2 listed 7 tools on 22 November and 2 on 5 December. Auto-pinning stopped at 5 tools (B 2 → 7, C 3 → 8).
- Monitor tab (6 December 2026): Application Insights toolsearch-lab-ai is connected to the project. Metrics are per toolbox version; user-token calls count as "Unattributed agent". `bench --reuse-versions` runs on the saved versions instead of fresh ones (only for generating Monitor traffic, never for article numbers). Traffic files: results/run-20261206-000932-monitor-traffic.csv (10 fresh D runs) and results/run-20261206-001149-monitor-traffic-reused-v213.csv (30 runs on D v213, 2 errors, one a 400 "call_tool requires a 'name' parameter"). The portal can't open v213, so the article screenshot (article/images/04-toolbox-monitor.jpg) shows v313.
- Portal (6 December 2026): toolboxes are at Build > Tools > Toolboxes, each MCP entry has a Tool search toggle, and each toolbox has a Monitor tab (tool selection retrieved vs selected, calls, errors) that needs Application Insights. With 300+ versions the portal said version 3 was "no longer available" while the REST API still returned it.
- The article draft is in article/ (article.md, companion.md, images/).

## Rules

- Don't change data/messages.json or the v1 descriptions in data/catalog.json after the first full run. That changes the experiment, and the article compares runs.
- Keep A and B identical except for the toolbox_search entry.
- Never put secrets in lab.env.example, the README or commits. lab.env and .lab/ are gitignored.
- When something about Foundry behaves differently from these assumptions, note it in the README's "If something fails" table: it's article material.
