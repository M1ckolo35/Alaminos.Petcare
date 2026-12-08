
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MyPetcare.Controllers;

namespace MyPetcare.Services
{
    public class GroqChatService : IGeminiChatService
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;
        private readonly ILogger<GroqChatService> _logger;

        public GroqChatService(
            IHttpClientFactory httpClientFactory,
            IConfiguration configuration,
            ILogger<GroqChatService> logger)
        {
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
            _logger = logger;
        }

        public async Task<GeminiChatResult> GeneratePetCareReplyAsync(
            string message,
            string? language,
            JsonElement? clientContext,
            IEnumerable<ChatController.ChatHistoryItem>? history,
            CancellationToken cancellationToken = default)
        {
            string trimmedMessage = (message ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(trimmedMessage))
            {
                return new GeminiChatResult(
                    false,
                    "Please enter a question about your pet.");
            }

            string contextSummary = FormatClientContext(clientContext);
            string fallbackReply = BuildFallbackReply(
                trimmedMessage,
                contextSummary);

            string? apiKey =
                Environment.GetEnvironmentVariable("GROQ_API_KEY")
                ?? _configuration["GROQ_API_KEY"]
                ?? _configuration["Groq:ApiKey"];

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                _logger.LogWarning("Groq API key is missing.");
                return new GeminiChatResult(true, fallbackReply);
            }

            string modelName =
                Environment.GetEnvironmentVariable("GROQ_MODEL")
                ?? _configuration["GROQ_MODEL"]
                ?? _configuration["Groq:Model"]
                ?? "llama-3.3-70b-versatile";

            string languageInstruction =
                string.IsNullOrWhiteSpace(language) ||
                language.Equals("auto", StringComparison.OrdinalIgnoreCase)
                    ? "Match the user's language naturally (English, Tagalog, or Taglish)."
                    : $"Respond clearly in {language.Trim()}.";

            var systemInstruction = new StringBuilder()
                .AppendLine("You are PetCareBoT, an intelligent, warm, and practical veterinary and pet-care AI assistant for MyPetcare (clinic hours: 7:00 AM - 6:00 PM).")
                .AppendLine("Respond like a helpful, well-structured AI assistant: give a clear direct answer first, use concise bullet points or short steps when listing practical advice, and bold key takeaways so it is easy to read in a chat bubble.")
                .AppendLine("Be conversational, supportive, and accurate about pet health, nutrition, grooming, vaccines, behavior, and clinic appointments. Ask a helpful follow-up question when useful.")
                .AppendLine("If the user describes urgent or severe symptoms (such as difficulty breathing, collapse, repeated vomiting/diarrhea with lethargy, uncontrolled bleeding, or suspected toxin/poison ingestion), clearly advise seeing a veterinarian right away.")
                .AppendLine(languageInstruction);

            if (!string.IsNullOrWhiteSpace(contextSummary))
            {
                systemInstruction.AppendLine(
                    $"Client and Clinic Context: {contextSummary}");
            }

            var messages = new List<object>
            {
                new
                {
                    role = "system",
                    content = systemInstruction.ToString()
                }
            };

            if (history != null)
            {
                foreach (var item in history.TakeLast(12))
                {
                    if (string.IsNullOrWhiteSpace(item.Content))
                        continue;

                    string role =
                        item.Role.Equals(
                            "assistant",
                            StringComparison.OrdinalIgnoreCase) ||
                        item.Role.Equals(
                            "model",
                            StringComparison.OrdinalIgnoreCase)
                            ? "assistant"
                            : "user";

                    messages.Add(new
                    {
                        role,
                        content = item.Content.Trim()
                    });
                }
            }

            messages.Add(new
            {
                role = "user",
                content = trimmedMessage
            });

            var payload = new
            {
                model = modelName.Trim(),
                messages,
                temperature = 0.7,
                max_completion_tokens = 700,
                stream = false
            };

            try
            {
                HttpClient client =
                    _httpClientFactory.CreateClient("GroqClient");

                using var request = new HttpRequestMessage(
                    HttpMethod.Post,
                    "chat/completions")
                {
                    Content = JsonContent.Create(payload)
                };

                request.Headers.Authorization =
                    new AuthenticationHeaderValue(
                        "Bearer",
                        apiKey.Trim());

                using var response = await client.SendAsync(
                    request,
                    cancellationToken);

                string rawBody = await response.Content
                    .ReadAsStringAsync(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning(
                        "Groq API error ({StatusCode}) for model {Model}: {Body}",
                        (int)response.StatusCode,
                        modelName,
                        rawBody);

                    return new GeminiChatResult(true, fallbackReply);
                }

                string replyText = ExtractGroqText(rawBody);

                if (string.IsNullOrWhiteSpace(replyText))
                {
                    _logger.LogWarning(
                        "Groq returned an empty response for model {Model}.",
                        modelName);

                    return new GeminiChatResult(true, fallbackReply);
                }

                return new GeminiChatResult(true, replyText.Trim());
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Exception while calling Groq API with model {Model}.",
                    modelName);

                return new GeminiChatResult(true, fallbackReply);
            }
        }

        private static string ExtractGroqText(string jsonPayload)
        {
            using var doc = JsonDocument.Parse(jsonPayload);
            var root = doc.RootElement;

            if (!root.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                return string.Empty;
            }

            var firstChoice = choices[0];

            if (!firstChoice.TryGetProperty("message", out var message) ||
                !message.TryGetProperty("content", out var content) ||
                content.ValueKind != JsonValueKind.String)
            {
                return string.Empty;
            }

            return content.GetString() ?? string.Empty;
        }

        private static string FormatClientContext(JsonElement? context)
        {
            if (!context.HasValue ||
                context.Value.ValueKind is
                    JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return string.Empty;
            }

            return context.Value.ValueKind == JsonValueKind.String
                ? context.Value.GetString() ?? string.Empty
                : context.Value.GetRawText();
        }

        private static string BuildFallbackReply(
            string message,
            string contextSummary)
        {
            string lower = message.ToLowerInvariant();

            if (lower.Contains("rabies") ||
                lower.Contains("vaccine") ||
                lower.Contains("vaccination"))
            {
                return "**Rabies & Vaccination Care:** Keep your pet's anti-rabies shots up to date and avoid unsupervised outdoor roaming. If a bite or scratch happens, wash the area thoroughly with soap and running water and consult a veterinarian or healthcare provider right away. Clinic hours are **7:00 AM – 6:00 PM**.";
            }

            if (lower.Contains("hour") ||
                lower.Contains("schedule") ||
                lower.Contains("appointment") ||
                lower.Contains("booking"))
            {
                return "Our clinic is open daily from **7:00 AM – 6:00 PM**. You can check or book appointments directly from your dashboard.";
            }

            if (!string.IsNullOrWhiteSpace(contextSummary))
            {
                return $"Clinic hours are **7:00 AM – 6:00 PM**. Available context: {contextSummary}";
            }

            return "Clinic hours are **7:00 AM – 6:00 PM**. Ask me about pet care, feeding, vaccines, or clinic visits!";
        }
    }
}
