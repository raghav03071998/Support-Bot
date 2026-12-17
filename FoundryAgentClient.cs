using Azure.AI.Extensions.OpenAI;
using Azure.AI.Projects;
using Azure.Identity;
using OpenAI.Responses;
#pragma warning disable AAIP002, OPENAI001
public class FoundryAgentClient
{
    private readonly ProjectResponsesClient _responses;

    public FoundryAgentClient(IConfiguration config)
    {
        var endpoint = config["Foundry:ProjectEndpoint"]
            ?? throw new InvalidOperationException("Foundry:ProjectEndpoint is not configured.");
        var agentName = config["Foundry:AgentName"]
            ?? throw new InvalidOperationException("Foundry:AgentName is not configured.");

        var projectClient = new AIProjectClient(new Uri(endpoint), new DefaultAzureCredential());
        _responses = projectClient.ProjectOpenAIClient.GetProjectResponsesClientForAgent(agentName);
    }

    public async Task<(string Text, string ResponseId)> AskAsync(string userText, string? previousResponseId = null)
    {
        ResponseResult response = await _responses.CreateResponseAsync(userText, previousResponseId);
        return (response.GetOutputText(), response.Id);
    }
}