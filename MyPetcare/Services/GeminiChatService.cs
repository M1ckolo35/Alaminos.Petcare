using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MyPetcare.Controllers;

namespace MyPetcare.Services
{
    public class GeminiChatService : IGeminiChatService
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;
        private readonly ILogger<GeminiChatService> _logger;

        public GeminiChatService(
            IHttpClientFactory httpClientFactory,
            IConfiguration configuration,
            ILogger<GeminiChatService> logger)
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
                return new GeminiChatResult(false, "Please enter a question about your pet.");
            }

            string contextSummary = FormatClientContext(clientContext);
            string fallbackReply = BuildFallbackReply(trimmedMessage, contextSummary);

            string? apiKey =
                Environment.GetEnvironmentVariable("GEMINI_API_KEY")
                ?? _configuration["GEMINI_API_KEY"]
                ?? _configuration["Gemini:ApiKey"]
                ?? Environment.GetEnvironmentVariable("GOOGLE_API_KEY");

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                _logger.LogWarning("Gemini API key is missing.");
                return new GeminiChatResult(true, fallbackReply);
            }

            string modelName =
                Environment.GetEnvironmentVariable("GEMINI_MODEL")
                ?? _configuration["GEMINI_MODEL"]
                ?? _configuration["Gemini:Model"]
                ?? "gemini-3.8-flash";

            string languageInstruction = string.IsNullOrWhiteSpace(language) ||
                language.Equals("auto", StringComparison.OrdinalIgnoreCase)
                ? "Match the user's language naturally (English, Tagalog, or Taglish)."
                : $"Respond clearly in {language.Trim()}.";

            var systemInstructionText = new StringBuilder()
                .AppendLine("You are PetCareBoT, an intelligent, warm, and practical veterinary and pet-care AI assistant for MyPetcare (clinic hours: 7:00 AM - 6:00 PM).")
                .AppendLine("Respond like a helpful, well-structured AI assistant: give a clear direct answer first, use concise bullet points or short steps when listing practical advice, and bold key takeaways so it is easy to read in a chat bubble.")
                .AppendLine("Be conversational, supportive, and accurate about pet health, nutrition, grooming, vaccines, behavior, and clinic appointments. Ask a helpful follow-up question when useful.")
                .AppendLine("If the user describes urgent or severe symptoms (such as difficulty breathing, collapse, repeated vomiting/diarrhea with lethargy, uncontrolled bleeding, or suspected toxin/poison ingestion), clearly advise seeing a veterinarian right away.")
                .AppendLine(languageInstruction);

            if (!string.IsNullOrWhiteSpace(contextSummary))
            {
                systemInstructionText.AppendLine($"Client and Clinic Context: {contextSummary}");
            }

            var contents = new List<object>();

            if (history != null)
            {
                foreach (var item in history.TakeLast(12))
                {
                    if (string.IsNullOrWhiteSpace(item.Content))
                        continue;

                    string role = item.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ||
                                  item.Role.Equals("model", StringComparison.OrdinalIgnoreCase)
                        ? "model"
                        : "user";

                    contents.Add(new
                    {
                        role,
                        parts = new[] { new { text = item.Content.Trim() } }
                    });
                }
            }

            contents.Add(new
            {
                role = "user",
                parts = new[] { new { text = trimmedMessage } }
            });

            var payload = new
            {
                system_instruction = new
                {
                    parts = new[] { new { text = systemInstructionText.ToString() } }
                },
                generationConfig = new
                {
                    temperature = 0.7,
                    maxOutputTokens = 700
                },
                contents
            };

            try
            {
                HttpClient client = _httpClientFactory.CreateClient("GeminiClient");
                string relativeUrl = $"v1beta/models/{Uri.EscapeDataString(modelName.Trim())}:generateContent";

                using var request = new HttpRequestMessage(HttpMethod.Post, relativeUrl)
                {
                    Content = JsonContent.Create(payload)
                };
                request.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey.Trim());

                using var response = await client.SendAsync(request, cancellationToken);
                string rawBody = await response.Content.ReadAsStringAsync(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning(
                        "Gemini API error ({StatusCode}) for model {Model}: {Body}",
                        (int)response.StatusCode,
                        modelName,
                        rawBody);
                    return new GeminiChatResult(true, fallbackReply);
                }

                string replyText = ExtractGeminiText(rawBody);
                if (string.IsNullOrWhiteSpace(replyText))
                {
                    _logger.LogWarning("Gemini API returned empty text for model {Model}: {Body}", modelName, rawBody);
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
                _logger.LogError(ex, "Exception while calling Gemini API with model {Model}.", modelName);
                return new GeminiChatResult(true, fallbackReply);
            }
        }

        private static string ExtractGeminiText(string jsonPayload)
        {
            using var doc = JsonDocument.Parse(jsonPayload);
            var root = doc.RootElement;

            if (!root.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array ||
                candidates.GetArrayLength() == 0)
            {
                return string.Empty;
            }

            var firstCandidate = candidates[0];
            if (!firstCandidate.TryGetProperty("content", out var content) ||
                !content.TryGetProperty("parts", out var parts) ||
                parts.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("text", out var textProp) &&
                    textProp.ValueKind == JsonValueKind.String)
                {
                    sb.Append(textProp.GetString());
                }
            }

            return sb.ToString();
        }

        private static string FormatClientContext(JsonElement? context)
        {
            if (!context.HasValue ||
                context.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return string.Empty;
            }

            return context.Value.ValueKind == JsonValueKind.String
                ? context.Value.GetString() ?? string.Empty
                : context.Value.GetRawText();
        }

        private static string BuildFallbackReply(string message, string contextSummary)
        {
            string lower = message.ToLowerInvariant();

            if (lower.Contains("rabies") || lower.Contains("vaccine") || lower.Contains("vaccination"))
            {
                return "**Rabies & Vaccination Care:** Keep your pet's anti-rabies shots up to date and avoid unsupervised outdoor roaming. If a bite or scratch happens, wash the area thoroughly with soap and running water and consult a veterinarian or healthcare provider right away. Clinic hours are **7:00 AM – 6:00 PM**.";
            }

            if (lower.Contains("hour") || lower.Contains("schedule") || lower.Contains("appointment") || lower.Contains("booking"))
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