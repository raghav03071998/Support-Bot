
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
app.MapPost("/api/messages", async (HttpRequest request, HttpResponse response, IAgentHttpAdapter adapter, IAgent agent, CancellationToken ct) =>
{
    await adapter.ProcessAsync(request, response, agent, ct);
});
//app.Run();

app.MapPost("/human/reply", async (ReplyRequest req, IAgent agent, IChannelAdapter adapter,
                                   TicketStore tickets, CancellationToken ct) =>
{
    var ticket = await tickets.GetAsync(req.ticketId);
    if (ticket is null) return Results.NotFound("No such ticket.");
    if (ticket.status == "closed") return Results.Conflict("Ticket is closed.");

    var support = (SupportAgent)agent;
    await support.Proactive.SendActivityAsync(adapter, ticket.customerReference,
        MessageFactory.Text(req.text), ct);

    if (ticket.status == "waiting")
        await tickets.TransitionAsync(ticket.id, ticket.conversationId, "waiting", "active");

    await tickets.AppendMessageAsync(ticket.id, ticket.conversationId, "agent", req.text);
    return Results.Ok();
});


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