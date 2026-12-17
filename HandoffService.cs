public enum Route { Bot, Relay, RelayWithAck }

public class HandoffService
{
    private readonly TicketStore _tickets;
    public HandoffService(TicketStore tickets) => _tickets = tickets;

    // The only place that decides who answers the customer
    public async Task<(Route route, Ticket? ticket)> RouteAsync(string conversationId)
    {
        var t = await _tickets.GetOpenForConversationAsync(conversationId);
        if (t is null) return (Route.Bot, null);
        if (t.status == "waiting" && !t.acknowledged) return (Route.RelayWithAck, t);
        return (Route.Relay, t);
    }
}