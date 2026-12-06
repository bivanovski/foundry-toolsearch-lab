// storeops: an MCP server with 40 store operations tools and canned data.
//
//   /v1/mcp  serves the original descriptions (vague ones and near copies included)
//   /v2/mcp  serves the rewritten descriptions
//
// Same tools, same names, same results. Only the descriptions differ, so the
// benchmark can measure what better descriptions alone are worth.

using ModelContextProtocol.Protocol;
using StoreOps.McpServer;

var builder = WebApplication.CreateBuilder(args);

var catalog = Catalog.Load(Path.Combine(AppContext.BaseDirectory, "catalog.json"));
builder.Services.AddSingleton(catalog);
builder.Services.AddHttpContextAccessor();

builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation { Name = "storeops", Version = "1.0.0" };
    })
    .WithHttpTransport(options => options.Stateless = true)
    .WithListToolsHandler((request, cancellationToken) =>
    {
        var variant = Variant(request.Services);
        var tools = catalog.Names
            .Select(name => new Tool
            {
                Name = name,
                Description = catalog.Description(name, variant),
                InputSchema = catalog.InputSchema(name),
            })
            .ToList();
        return ValueTask.FromResult(new ListToolsResult { Tools = tools });
    })
    .WithCallToolHandler((request, cancellationToken) =>
    {
        var name = request.Params?.Name ?? string.Empty;
        if (!catalog.Contains(name))
        {
            return ValueTask.FromResult(new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock { Text = $"Unknown tool: {name}" }],
            });
        }

        var text = catalog.SampleResult(name, request.Params?.Arguments);
        return ValueTask.FromResult(new CallToolResult
        {
            Content = [new TextContentBlock { Text = text }],
        });
    });

var app = builder.Build();

app.MapGet("/", () => Results.Text(
    "storeops MCP server\n/v1/mcp  original tool descriptions\n/v2/mcp  rewritten tool descriptions\n"));
app.MapGet("/healthz", () => Results.Ok("ok"));

// One mapping, the variant comes from the route: /v1/mcp or /v2/mcp.
app.MapMcp("/{variant}/mcp");

app.Run();

static string Variant(IServiceProvider? services)
{
    var http = services?.GetService<IHttpContextAccessor>()?.HttpContext;
    var value = http?.Request.RouteValues["variant"]?.ToString();
    return value == "v2" ? "v2" : "v1";
}
