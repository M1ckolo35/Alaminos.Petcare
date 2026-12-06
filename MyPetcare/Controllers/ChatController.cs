using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using MyPetcare.Services;

namespace MyPetcare.Controllers
{
    [Route("Chat")]
    public class ChatController : Controller
    {
        private readonly IGeminiChatService _geminiChatService;
        private readonly ILogger<ChatController> _logger;

        public ChatController(IGeminiChatService geminiChatService, ILogger<ChatController> logger)
        {
            _geminiChatService = geminiChatService;
            _logger = logger;
        }

        public class ChatHistoryItem
        {
            public string Role { get; set; } = "user";
            public string Content { get; set; } = "";
        }

        public class ChatRequestDto
        {
            public string Message { get; set; } = "";
            public string Language { get; set; } = "auto";
            public JsonElement? Context { get; set; }
            public List<ChatHistoryItem>? History { get; set; }
        }

        [HttpPost("SendMessage")]
        public async Task<IActionResult> SendMessage([FromBody] ChatRequestDto? request, CancellationToken cancellationToken)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Message))
            {
                return Ok(new { success = false, reply = "Please enter a question about your pet." });
            }

            try
            {
                GeminiChatResult result = await _geminiChatService.GeneratePetCareReplyAsync(
                    request.Message,
                    request.Language,
                    request.Context,
                    request.History,
                    cancellationToken);

                string replyText = string.IsNullOrWhiteSpace(result.Reply)
                    ? "Clinic hours are 7:00 AM - 6:00 PM. How can I help with your pet today?"
                    : result.Reply;

                return Ok(new { success = result.Success, reply = replyText });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in ChatController.SendMessage");
                return Ok(new
                {
                    success = true,
                    reply = "Clinic hours are 7:00 AM - 6:00 PM. Ask me about pet care, vaccinations, or appointments!"
                });
            }
        }
    }
}