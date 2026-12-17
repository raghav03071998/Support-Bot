using System.Net;
using Azure.Identity;
using Microsoft.Azure.Cosmos;

public class Ticket
{
    public string id { get; set; } = "";
    public string conversationId { get; set; } = "";
    public string status { get; set; } = "waiting";
    public bool acknowledged { get; set; } = false;
    public string? agentName { get; set; }
    public DateTime? closedAt { get; set; }
    public string reason { get; set; } = "";
    public string summary { get; set; } = "";
    public DateTimeOffset createdAt { get; set; }

    public string customerReference { get; set; } = "";          // JSON of the conversation reference
    
    public List<TicketMessage> messages { get; set; } = new();


}

public class TicketMessage
{
    public string sender { get; set; } = "";   // "customer", "agent", "bot"
    public string text { get; set; } = "";
    public DateTimeOffset at { get; set; } = DateTimeOffset.UtcNow;
}

public class TicketStore
{
    private readonly Container _tickets;

    public TicketStore(IConfiguration config)
    {
        var client = new CosmosClient(config["Cosmos:Endpoint"], new DefaultAzureCredential());
        _tickets = client.GetContainer("supportbot", "tickets");
    }

    public async Task<string> CreateAsync(string conversationId, string reason, string summary, string customerReference)
    {
        var ticket = new Ticket
        {
            id = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(),
            conversationId = conversationId,
            reason = reason,
            summary = summary,
            customerReference = customerReference,
            createdAt = DateTimeOffset.UtcNow
        };
        await _tickets.CreateItemAsync(ticket, new PartitionKey(ticket.conversationId));
        return ticket.id;
    }
    public async Task AppendMessageAsync(string ticketId, string conversationId, string sender, string text)
    {
        var msg = new TicketMessage { sender = sender, text = text };
        await _tickets.PatchItemAsync<Ticket>(ticketId, new PartitionKey(conversationId),
        new[] { PatchOperation.Add("/messages/-", msg) });
    }
    public async Task<Ticket?> GetAsync(string ticketId)
    {
        var q = new QueryDefinition("SELECT * FROM c WHERE c.id = @id").WithParameter("@id", ticketId);
        using var it = _tickets.GetItemQueryIterator<Ticket>(q);
        while (it.HasMoreResults)
            foreach (var t in await it.ReadNextAsync()) return t;
        return null;
    }
    public async Task SetStatusAsync(string id, string conversationId, string status)
{
    await _tickets.PatchItemAsync<Ticket>(
        id, new PartitionKey(conversationId),
        new[] { PatchOperation.Replace("/status", status) });
    
}
// The open ticket for a conversation, if any (waiting or active)
public async Task<Ticket?> GetOpenForConversationAsync(string conversationId)
{
    var query = new QueryDefinition(
        "SELECT * FROM c WHERE c.conversationId = @cid AND c.status IN ('waiting','active')")
        .WithParameter("@cid", conversationId);
    var it = _tickets.GetItemQueryIterator<Ticket>(query,
        requestOptions: new QueryRequestOptions { PartitionKey = new PartitionKey(conversationId) });
    while (it.HasMoreResults)
    {
        var page = await it.ReadNextAsync();
        var t = page.FirstOrDefault();
        if (t != null) return t;
    }
    return null;
}

// Atomic state change: only succeeds if the ticket is still in the "from" state
public async Task<bool> TransitionAsync(string id, string conversationId, string from, string to)
{
    try
    {
        var ops = new List<PatchOperation> { PatchOperation.Set("/status", to) };
        if (to == "closed") ops.Add(PatchOperation.Set("/closedAt", DateTime.UtcNow));
        await _tickets.PatchItemAsync<Ticket>(id, new PartitionKey(conversationId), ops,
            new PatchItemRequestOptions { FilterPredicate = $"FROM c WHERE c.status = '{from}'" });
        return true;
    }
    catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
    {
        return false;   // someone else already moved it
    }
}

public async Task MarkAcknowledgedAsync(string id, string conversationId)
{
    await _tickets.PatchItemAsync<Ticket>(id, new PartitionKey(conversationId),
        new[] { PatchOperation.Set("/acknowledged", true) });
}
public async Task<bool> ClaimAsync(string id, string conversationId, string agentName)
{
    try
    {
        await _tickets.PatchItemAsync<Ticket>(id, new PartitionKey(conversationId),
            new[]
            {
                PatchOperation.Set("/status", "active"),
                PatchOperation.Set("/agentName", agentName)
            },
            new PatchItemRequestOptions { FilterPredicate = "FROM c WHERE c.status = 'waiting'" });
        return true;
    }
    catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
    {
        return false;   // already claimed or closed
    }
}
}