
using Microsoft.Agents.Builder;
using Microsoft.Agents.Hosting.AspNetCore;
using Microsoft.Agents.Storage;
using Microsoft.AspNetCore.Builder;
using Azure.Identity;
using Microsoft.Agents.Storage.CosmosDb;
using Microsoft.Agents.Core.Models;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient();
builder.AddAgentApplicationOptions();
builder.AddAgent<SupportAgent>();
builder.Services.AddAgentAspNetAuthentication(builder.Configuration);
builder.Services.AddSingleton<IStorage, MemoryStorage>();
builder.Services.AddSingleton<FoundryAgentClient>();
builder.Services.AddSingleton<TicketStore>();
builder.Services.AddSingleton<HandoffService>();
//builder.Services.AddSingleton<IStorage, MemoryStorage>();
builder.Services.AddSingleton<IStorage>(sp =>
{
    var options = new CosmosDbPartitionedStorageOptions
    {
        CosmosDbEndpoint = "https://cosmos-supportbot-dev.documents.azure.com:443/",
        DatabaseId = "supportbot",
        ContainerId = "agentstate",
        TokenCredential = new DefaultAzureCredential()
    };
    return new CosmosDbPartitionedStorage(options);
});
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSingleton<IOutboundHostValidator>(new OutboundHostValidator(
        new OutboundHostValidatorOptions
        {
            Enabled = true,
            Hosts = { "localhost", "127.0.0.1" },
            AllowPrivateNetworkAddresses = true,   // loopback counts as private
            AllowHttpForLoopback = true            // the Playground uses http://localhost
        }));
}
var app = builder.Build();
if (app.Environment.IsDevelopment())
{
    var channelAdapter = app.Services.GetRequiredService<IChannelAdapter>();
    if (channelAdapter is ChannelServiceAdapterBase baseAdapter)
        baseAdapter.AllowAnonymousProactive = true;
}
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/", () => "Support bot is running");   // quick check that the deploy works
var incoming = app.MapPost("/api/messages", async (HttpRequest request, HttpResponse response,
    IAgentHttpAdapter adapter, IAgent agent, CancellationToken ct) =>
{
    await adapter.ProcessAsync(request, response, agent, ct);
});
if (!app.Environment.IsDevelopment())
    incoming.RequireAuthorization();
//app.Run();

var humanApi = app.MapGroup("/human");
humanApi.AddEndpointFilter(async (ctx, next) =>
{
    var expected = app.Configuration["Human:ApiKey"];
    var supplied = ctx.HttpContext.Request.Headers["x-api-key"].ToString();
    if (!app.Environment.IsDevelopment() &&
        (string.IsNullOrEmpty(expected) || supplied != expected))
        return Results.Unauthorized();
    return await next(ctx);
});

humanApi.MapPost("/reply", async (ReplyRequest req, IAgent agent, IChannelAdapter adapter,
                                  TicketStore tickets, CancellationToken ct) => {  });
humanApi.MapPost("/claim", async (ClaimRequest req ) => { });
humanApi.MapPost("/close", async (CloseRequest req ) => { });


app.MapPost("/human/claim", async (ClaimRequest req, IAgent agent, IChannelAdapter adapter,
                                   TicketStore tickets, CancellationToken ct) =>
{
    var ticket = await tickets.GetAsync(req.ticketId);
    if (ticket is null) return Results.NotFound("No such ticket.");
    if (!await tickets.ClaimAsync(ticket.id, ticket.conversationId, req.agentName))
        return Results.Conflict("Ticket is already claimed or closed.");

    var support = (SupportAgent)agent;
    await support.Proactive.SendActivityAsync(adapter, ticket.customerReference,
        MessageFactory.Text($"{req.agentName} from our support team has joined the chat."), ct);
    return Results.Ok();
});

app.MapPost("/human/close", async (CloseRequest req, IAgent agent, IChannelAdapter adapter,
                                   TicketStore tickets, CancellationToken ct) =>
{
    var ticket = await tickets.GetAsync(req.ticketId);
    if (ticket is null) return Results.NotFound("No such ticket.");
    if (!await tickets.TransitionAsync(ticket.id, ticket.conversationId, ticket.status, "closed"))
        return Results.Conflict("Ticket is already closed or changed.");

    var support = (SupportAgent)agent;
    await support.Proactive.SendActivityAsync(adapter, ticket.customerReference,
        MessageFactory.Text($"Your ticket {ticket.id} has been resolved. If you need anything else, just ask me."), ct);
    return Results.Ok();
});
app.Run();

public record ClaimRequest(string ticketId, string agentName);
public record CloseRequest(string ticketId);

public record ReplyRequest(string ticketId, string text);