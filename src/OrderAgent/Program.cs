// The order agent as a hosted agent in Foundry Agent Service.
// It has no tools of its own: everything comes from the toolbox named in TOOLBOX_NAME,
// through the toolbox's consumer endpoint, which always serves the default version.
// Promote the version you want in production with: lab toolbox promote C
//
// Pattern from Microsoft Learn, "Create and manage a toolbox in Foundry" (.NET hosted agent).

using Azure.AI.Projects;
using Azure.Identity;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Foundry.Hosting;

// Variables prefixed FOUNDRY_ are reserved in hosted agents and can be overwritten, so these use AZURE_AI_ and TOOLBOX_.
string projectEndpoint = Environment.GetEnvironmentVariable("AZURE_AI_PROJECT_ENDPOINT")
    ?? throw new InvalidOperationException("AZURE_AI_PROJECT_ENDPOINT is not set.");
string deploymentName = Environment.GetEnvironmentVariable("AZURE_AI_MODEL_DEPLOYMENT_NAME")
    ?? throw new InvalidOperationException("AZURE_AI_MODEL_DEPLOYMENT_NAME is not set.");
string toolboxName = Environment.GetEnvironmentVariable("TOOLBOX_NAME") ?? "support-desk-tools";

string instructions = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "instructions.md"));

var credential = new DefaultAzureCredential();

AIAgent agent = new AIProjectClient(new Uri(projectEndpoint), credential)
    .AsAIAgent(
        model: deploymentName,
        instructions: instructions,
        name: "order-agent");

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddFoundryResponses(agent);
builder.Services.AddFoundryToolboxes(credential, toolboxName);

var app = builder.Build();
app.MapFoundryResponses();
app.Run();
