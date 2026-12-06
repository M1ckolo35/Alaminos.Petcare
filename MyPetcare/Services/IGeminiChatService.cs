using System.Text.Json;
using MyPetcare.Controllers;

namespace MyPetcare.Services
{
    public interface IGeminiChatService
    {
        Task<GeminiChatResult> GeneratePetCareReplyAsync(
            string message,
            string? language,
            JsonElement? clientContext,
            IEnumerable<ChatController.ChatHistoryItem>? history,
            CancellationToken cancellationToken = default);
    }

    public sealed record GeminiChatResult(bool Success, string Reply);
}