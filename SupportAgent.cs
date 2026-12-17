//namespace support_agent_bot
//{
    using Microsoft.Agents.Builder;
    using Microsoft.Agents.Builder.App;
    using Microsoft.Agents.Builder.State;
    using Microsoft.Agents.Core.Models;
    using System;
    using System.Text.RegularExpressions;

    public class SupportAgent : AgentApplication
    {
        private readonly FoundryAgentClient _foundry;
        private readonly TicketStore _tickets;
        private readonly HandoffService _handoff;
public SupportAgent(AgentApplicationOptions options, FoundryAgentClient foundry,
                    TicketStore ticketStore, HandoffService handoff) : base(options)
{
    _foundry = foundry;
    _tickets = ticketStore;
    _handoff = handoff;
    OnConversationUpdate(ConversationUpdateEvents.MembersAdded, WelcomeAsync);
    OnActivity(ActivityTypes.Message, OnMessageAsync, rank: RouteRank.Last);
}
        // Initial message to new customer 
        private async Task WelcomeAsync(ITurnContext turnContext, ITurnState turnState, CancellationToken ct)
        {
            foreach (ChannelAccount member in turnContext.Activity.MembersAdded)
                if (member.Id != turnContext.Activity.Recipient.Id)
                    await turnContext.SendActivityAsync(MessageFactory.Text("Hello! How can I help with your Contoso Fiber service?"), cancellationToken: ct);
        }
        // On every turn message 
        private async Task OnMessageAsync(ITurnContext turnContext, ITurnState turnState, CancellationToken ct)
        {
            Console.WriteLine("[handler] reached");
            var text = turnContext.Activity.Text ?? "";
            var conversationId = turnContext.Activity.Conversation.Id;
            
    // 1. Already with a human: don't call the agent.
            var (route, ticket) = await _handoff.RouteAsync(conversationId);
if (route != Route.Bot)
{
    await _tickets.AppendMessageAsync(ticket!.id, conversationId, "customer", text);
    if (route == Route.RelayWithAck)
    {
        await _tickets.MarkAcknowledgedAsync(ticket.id, conversationId);
        await turnContext.SendActivityAsync(
            "Thanks, I've added that to your ticket. An agent will reply here shortly.",
            cancellationToken: ct);
    }
    return;
}   
            //var previous = turnState.Conversation.GetValue<string>("lastResponseId");
            try
            {
                var previous = turnState.Conversation.GetValue<string>("lastResponseId");
                var (answer, responseId) = await _foundry.AskAsync(turnContext.Activity.Text, previous);
                turnState.Conversation.SetValue("lastResponseId", responseId);
                 bool userAsked = System.Text.RegularExpressions.Regex.IsMatch(
                 text, @"\b(human|person|agent|representative|someone)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                bool agentSignalled = answer.Contains("[[HANDOFF]]");
                answer = answer.Replace("[[HANDOFF]]", "").Trim();
                answer = Regex.Replace(answer, "【[^】]*】", "").Trim();
             //   await turnContext.SendActivityAsync(answer, ...);
                await turnContext.SendActivityAsync(answer, cancellationToken: ct);
                 if (userAsked || agentSignalled)
           {
                    var (summary, _) = await _foundry.AskAsync(
                "Summarize this conversation for a human support agent in three short lines: the customer's issue, what was already tried, and anything the agent should know. Do not include the token [[HANDOFF]].",
                     responseId); 
                   var proactiveId = await Proactive.StoreConversationAsync(turnContext, ct);
                   var id = await _tickets.CreateAsync(conversationId,agentSignalled ? "agent-signalled" : "user-request", summary, proactiveId);
              //     turnState.Conversation.SetValue("mode", "human");
                //   turnState.Conversation.SetValue("ticketId", id);

           // await turnContext.SendActivityAsync(
    //$"I've passed this to our support team. Your ticket number is {id}.",
    //cancellationToken: ct);
            await turnContext.SendActivityAsync($"I've passed this to our support team. Your ticket number is {id}.", cancellationToken: ct);
        }
            }
            catch(Exception ex)
            {
                Console.WriteLine(ex);   // temporary: lets us see how a guardrail block or auth error looks
        await turnContext.SendActivityAsync(
            "Sorry, I couldn't process that. Would you like me to connect you to a human agent?",
            cancellationToken: ct);
            }

        }
    }
//}
