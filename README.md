# Tool Search and Toolboxes in Foundry Agent Service, measured

An order agent for a fictional electronics store, with 40 tools in 5 domains, all reached through one Foundry toolbox. The lab runs 30 customer messages against 3 versions of that toolbox and records what each one costs in tokens, wrong tool calls and time.

| Version | What the model gets |
| --- | --- |
| **A** | All 40 tool definitions on every request, original descriptions |
| **B** | Tool search on: `tool_search` and `call_tool` only, original descriptions |
| **C** | Tool search on, rewritten descriptions, 1 pinned tool, extra search text for 5 tools |
| **D** | Same as C without the pin. Added after the first full run to measure the pin on its own; run it with `toolbox create D` and `bench --configs D` |

Companion repo for the article *Tool governance at scale: Tool Search and Toolboxes in Foundry Agent Service*.

## What's in here

```
data/
  catalog.json          40 tools: name, domain, v1 and v2 description, parameters, canned result
  messages.json         30 customer messages, each with the tool(s) that count as correct
  instructions.md       the order agent's instructions, shared by every run
  toolbox-tuning.json   pins and additional_search_text used by version C
src/
  StoreOps.McpServer/   MCP server, official C# SDK. /v1/mcp original descriptions, /v2/mcp rewritten
  Lab/                  CLI: creates toolbox versions, runs the benchmark, writes the report
  OrderAgent/           the same agent as a Foundry hosted agent (production shape, optional)
Dockerfile              container for the MCP server
```

The `Lab` benchmark plays the agent itself: it connects to a toolbox version over MCP, hands the tools to the model, executes whatever the model calls through the toolbox, and loops until the model answers. That's the same loop a hosted agent runs, and doing it in the lab means every model call's token usage and every tool call is recorded exactly. It talks to MCP and the model over plain HTTP, so its only package is `Azure.Identity`.

## Before you start

- .NET 10 SDK
- Azure CLI, signed in with `az login`
- A Foundry project in a region that supports toolboxes, with a chat model deployment that supports tool calling
- Roles for your account: **Foundry User** on the project (toolboxes), and **Cognitive Services OpenAI User** on the Foundry resource (model calls). Or set `LAB_OPENAI_KEY` instead of the second one.

## Steps

### 1. Configure

```bash
cp lab.env.example lab.env
```

Fill in the project endpoint, the resource endpoint and the model deployment name. Leave `LAB_MCP_BASE_URL` for step 3.

### 2. Build and try the MCP server locally

```bash
dotnet build
dotnet run --project src/StoreOps.McpServer --urls http://localhost:5080
```

In a second terminal:

```bash
curl -s http://localhost:5080/v1/mcp \
  -H "Content-Type: application/json" -H "Accept: application/json, text/event-stream" \
  -d '{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}'
```

You should get 40 tools. Swap `/v1/` for `/v2/` to see the rewritten descriptions.

### 3. Deploy the MCP server

Foundry has to reach it, so it needs a public HTTPS address. Azure Container Apps from the repo root:

```bash
az containerapp up --name storeops --resource-group <rg> --location <region> \
  --source . --ingress external --target-port 8080
```

Put the app's URL in `LAB_MCP_BASE_URL` (no trailing slash, no `/v1/mcp`). The demo server has no authentication and returns canned data. Delete it when you're done.

### 4. Create the three toolbox versions

```bash
dotnet run --project src/Lab -- toolbox create all
dotnet run --project src/Lab -- toolbox list
```

`toolbox list` shows what the model sees for each version. Expect 40 tools for A, `tool_search` and `call_tool` for B, and the same plus the pinned `get_order_status` for C. Version numbers are saved in `.lab/toolbox-versions.json`.

### 5. Watch one conversation

```bash
dotnet run --project src/Lab -- ask B "I moved last week. Please send order 51907 to my new address, Partizanska 14, 1000 Skopje."
```

Prints every `tool_search` query, what came back, which tool was called and the token count. Good source for the article's screenshots and failure cases.

### 6. Smoke test, then the full run

```bash
dotnet run --project src/Lab -- smoke     # 30 runs
dotnet run --project src/Lab -- bench     # 270 runs: 30 messages x 3 reps x A, B, C
```

Check the token total after the smoke test before starting the full run. Every run appends a row to `results/run-*.csv` as it finishes and the report lands in `results/report-*.md`. If a run is cut short, rebuild the report from the CSV:

```bash
dotnet run --project src/Lab -- summarize results/run-<timestamp>.csv
```

Useful options: `--configs A,B` `--reps 1` `--only s1,b1,b6` `--delay 500` (milliseconds between runs, if you hit rate limits).

### 7. Optional: deploy the hosted agent

`src/OrderAgent` is the production shape: a hosted agent with no tools of its own that reads everything from the toolbox's consumer endpoint, which serves the default version. Promote the version you want first:

```bash
dotnet run --project src/Lab -- toolbox promote C
```

Then deploy it as a hosted agent, for example from the Foundry Toolkit for Visual Studio Code. Set `AZURE_AI_PROJECT_ENDPOINT`, `AZURE_AI_MODEL_DEPLOYMENT_NAME` and `TOOLBOX_NAME`. The agent's identity needs the Foundry User role on the project.

## What the report measures

| Metric | How |
| --- | --- |
| Input tokens per request | Sum of `prompt_tokens` over every model call in the conversation, tool results included |
| Input tokens on the first call | What the model reads before doing anything: instructions, message, tool definitions |
| Wrong first tool | First business tool called isn't in the message's `expected` list. `tool_search` doesn't count as a business tool; for `call_tool`, the tool it invokes does |
| Expected tool never called | The right tool didn't come up anywhere in the conversation |
| Model calls per request | One per round trip to the model |
| Response time | From the first model call to the final answer. Connecting to the toolbox and listing tools isn't timed |

Each model turn is limited to one tool call (`parallel_tool_calls: false`) so "first tool" has a single meaning. A conversation is capped at 8 model calls.

## If something fails

| Symptom | Likely fix |
| --- | --- |
| Build errors in `StoreOps.McpServer` or `OrderAgent` | Their packages are prerelease and float to the latest version. Fix the API names or pin an older version, then pin the version that works |
| Restore fails with NU1605 "Detected package downgrade: Azure.AI.Projects" | `Microsoft.Agents.AI.Foundry.Hosting` 1.28 needs `Azure.AI.Projects` 3.0.0-beta.5 or newer. Both are now pinned in `OrderAgent.csproj` |
| `toolbox list` fails with "Unsupported protocol version" (-32022) | The toolbox MCP endpoint accepts only protocol versions `2025-11-25` and `2026-07-28` (November 2026). `McpHttpClient` requests `2025-11-25` and then sends the negotiated version |
| `listed_tools` for B or C climbs during a run (2 → 7) and the model calls tools without searching | Auto-pinning. Seen November 2026: one call was enough to pin a tool, and pins are kept per toolbox version (a new version, or a new toolbox, starts clean at 2 tools). The docs give no threshold and no way to turn it off or reset it. Pins age out: a version with 7 auto-pinned tools on 22 November listed 2 again on 5 December. The list stopped growing at 5 auto-pinned tools (B 2 → 7, C 3 → 8). The lab now runs B and C on a fresh version every time (see "Notes on fairness"); if `listed_tools` isn't 2 or 3, check `RunFreshAsync` in `Bench.cs` |
| The portal says a toolbox version is "no longer available" | Seen with 300+ versions (December 2026): the portal's version picker pages through versions and a deep link to an old one failed, while `GET .../versions/{n}` still returned it. Check with the REST API before assuming a version is gone |
| Every tool counts as "wrong first tool" | The toolbox lists MCP tools as `<server_label>___<tool>`, e.g. `storeops___get_order_status`. Microsoft Learn shows `{server_label}.{tool_name}` with a period, but the endpoint served 3 underscores (November 2026). `Short()` in `Bench.cs` handles both; check it if the separator changes |
| `toolbox create` returns 4xx about a preview feature | Set `LAB_FOUNDRY_FEATURES=Toolboxes=V1Preview` |
| `toolbox list` returns 0 tools | The MCP server URL isn't reachable from Foundry. Open `<LAB_MCP_BASE_URL>/` in a browser |
| Model calls return 401 | Add the Cognitive Services OpenAI User role, or set `LAB_OPENAI_KEY` |
| Model calls return 404 | `LAB_OPENAI_ENDPOINT` should be the resource URL without `/api/projects/...`, and `LAB_MODEL` the deployment name |
| `ask` shows `call_tool (unknown)` | The toolbox names the target tool with an argument key the lab doesn't know. The raw arguments are printed next to it; add the key in `CallToolTarget` in `Bench.cs` |
| Many 429s | Add `--delay 1000`, or raise the deployment's rate limit |

## Notes on fairness

- A and B use the same MCP endpoint and the same descriptions. The only difference is tool search.
- C changes three things at once (descriptions, pins, search text), because that's what a team would do. D isolates the pin: it's C with the `pin` entries removed. To isolate something else, edit `toolbox-tuning.json` or point C at `/v1/mcp` in `ToolboxAdmin.cs`.
- Some messages accept more than one first tool: "Where is my order" can fairly start with status or tracking.
- Auto-pinning pins tools a user has called, and the pins are kept per toolbox version. Reusing one version would let earlier runs change what later runs see. So `bench`, `smoke` and `ask` create a fresh B, C or D version, from the same body as `toolbox create`, right before every B, C and D run. A has no tool search and runs on its saved version. A full A, B, C bench therefore adds about 180 versions to the toolbox, and a D bench 90 more. The `toolbox_version` and `listed_tools` columns in the CSV record which version each run used and how many tools the model saw (40 for A, 2 for B and D, 3 for C).
