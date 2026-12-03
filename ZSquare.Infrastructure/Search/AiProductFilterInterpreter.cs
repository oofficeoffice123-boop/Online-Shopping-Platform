using ZSquare.Application.Search;
using ZSquare.Infrastructure.Chat;

namespace ZSquare.Infrastructure.Search;

public sealed class AiProductFilterInterpreter(CohereChatClient chatClient)
    : IProductFilterInterpreter
{
    public async Task<string> InterpretAsync(
        string systemPrompt,
        string userQuery,
        CancellationToken cancellationToken = default)
    {
        return await chatClient.GenerateJsonAsync(
        [
            new CohereChatMessage("system", systemPrompt),
            new CohereChatMessage("user", userQuery)
        ], cancellationToken);
    }
}
