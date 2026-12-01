using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace MyPetcare.Controllers
{
    [Route("Chat")]
    public class ChatController : Controller
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;
        private readonly ILogger<ChatController> _logger;

        public ChatController(
            IHttpClientFactory httpClientFactory,
            IConfiguration configuration,
            ILogger<ChatController> logger)
        {
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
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
        public async Task<IActionResult> SendMessage([FromBody] ChatRequestDto request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Message))
            {
                return BadRequest(new { success = false, reply = "Please enter a question about your pet." });
            }

            string? configKey = _configuration["Gemini:ApiKey"];
            string? envKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
            string? apiKey = (configKey ?? envKey)?.Trim();

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                _logger.LogWarning("Gemini API key is missing from configuration and environment variables.");
                return Ok(new { success = false, reply = "Gemini API key is not configured yet." });
            }

            string langInstruction = string.Equals(request.Language, "auto", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(request.Language)
                ? "Always reply in the exact language the user uses (including English, Tagalog, Ilokano, Spanish, or any other language). If the user mixes languages, reply naturally in that same mix."
                : $"Always reply clearly and naturally in {request.Language}.";

            string portalContextJson = request.Context.HasValue && request.Context.Value.ValueKind != JsonValueKind.Null
                ? request.Context.Value.GetRawText()
                : "{}";

            string systemPrompt = $"""
                You are PetCareBoT, a helpful, friendly pet care assistant for MyPetcare (Alaminos City Veterinary Office client portal).
                {langInstruction}

                Your focus:
                - Answer all pet-related questions clearly and accurately: dogs, cats, birds, rabbits, livestock, and other companion animals, including health, symptoms, vaccines, deworming, rabies prevention, nutrition, feeding, grooming, behavior, training, hygiene, and clinic appointments/hours (7:00 AM - 6:00 PM with a 1-hour gap).
                - Keep responses easy to read, practical, and natural—use short paragraphs or bullet points when helpful.
                - For severe symptoms, trauma, poisoning, trouble breathing, or urgent emergencies, clearly advise immediate evaluation by a licensed veterinarian.
                - If a user asks something completely unrelated to pets or veterinary care, politely let them know you specialize in pet care and clinic questions and invite them to ask a pet-related question.

                Portal context (JSON):
                {portalContextJson}
                """;

            var contents = new List<object>();
            if (request.History != null)
            {
                foreach (var item in request.History.TakeLast(10))
                {
                    if (string.IsNullOrWhiteSpace(item.Content)) continue;

                    string role = string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(item.Role, "model", StringComparison.OrdinalIgnoreCase)
                        ? "model"
                        : "user";

                    if (contents.Count > 0)
                    {
                        var prev = contents[^1];
                        var prevRole = prev.GetType().GetProperty("role")?.GetValue(prev)?.ToString();
                        if (prevRole == role) continue;
                    }

                    contents.Add(new
                    {
                        role,
                        parts = new[] { new { text = item.Content.Trim() } }
                    });
                }
            }

            if (contents.Count > 0)
            {
                var last = contents[^1];
                var lastRole = last.GetType().GetProperty("role")?.GetValue(last)?.ToString();
                if (lastRole == "user")
                {
                    contents.RemoveAt(contents.Count - 1);
                }
            }

            contents.Add(new
            {
                role = "user",
                parts = new[] { new { text = request.Message.Trim() } }
            });

            var payload = new
            {
                system_instruction = new
                {
                    parts = new[] { new { text = systemPrompt } }
                },
                contents,
                generationConfig = new
                {
                    temperature = 0.5,
                    maxOutputTokens = 1536
                }
            };

            string url = "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent";

            try
            {
                using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url);
                httpRequest.Headers.Add("x-goog-api-key", apiKey);
                httpRequest.Content = new StringContent(
                    JsonSerializer.Serialize(payload),
                    Encoding.UTF8,
                    "application/json"
                );

                var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(30);

                using var httpResponse = await client.SendAsync(httpRequest);
                string rawJson = await httpResponse.Content.ReadAsStringAsync();

                if (!httpResponse.IsSuccessStatusCode)
                {
                    string geminiErrorMessage = ExtractGeminiError(rawJson);
                    int statusCode = (int)httpResponse.StatusCode;

                    _logger.LogError(
                        "Gemini API returned {StatusCode} ({ReasonPhrase}). Error: {GeminiError} | Raw: {RawJson}",
                        statusCode,
                        httpResponse.ReasonPhrase,
                        geminiErrorMessage,
                        rawJson
                    );

                    string userMessage = statusCode switch
                    {
                        400 => $"Gemini bad request (400): {geminiErrorMessage}",
                        401 or 403 => $"Gemini API key rejected ({statusCode}). Check your key configuration.",
                        404 => $"Gemini model or endpoint not found (404): {geminiErrorMessage}",
                        429 => "Gemini rate limit or quota reached (429). Please try again shortly.",
                        >= 500 => $"Gemini server error ({statusCode}). Please try again in a moment.",
                        _ => $"Unable to reach Gemini right now (HTTP {statusCode})."
                    };

                    return Ok(new { success = false, reply = userMessage });
                }

                using var doc = JsonDocument.Parse(rawJson);
                string? answerText = ExtractAnswerText(doc.RootElement);

                if (string.IsNullOrWhiteSpace(answerText))
                {
                    string? blockReason = doc.RootElement.TryGetProperty("promptFeedback", out var pf) &&
                                          pf.TryGetProperty("blockReason", out var br)
                        ? br.GetString()
                        : null;

                    _logger.LogWarning(
                        "Gemini returned 200 OK but no text content. BlockReason: {BlockReason} | Raw: {RawJson}",
                        blockReason ?? "none",
                        rawJson
                    );

                    string emptyReply = !string.IsNullOrWhiteSpace(blockReason)
                        ? $"Response was blocked ({blockReason}). Try rephrasing your question."
                        : "Empty response from Gemini.";

                    return Ok(new { success = false, reply = emptyReply });
                }

                return Ok(new { success = true, reply = answerText.Trim() });
            }
            catch (TaskCanceledException ex)
            {
                _logger.LogError(ex, "Request to Gemini timed out.");
                return Ok(new { success = false, reply = "Gemini took too long to respond (request timed out)." });
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Network error while calling Gemini API.");
                return Ok(new { success = false, reply = $"Network error reaching Gemini: {ex.Message}" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error in ChatController.SendMessage.");
                return Ok(new { success = false, reply = $"Unexpected error: {ex.Message}" });
            }
        }

        private static string ExtractGeminiError(string rawJson)
        {
            if (string.IsNullOrWhiteSpace(rawJson)) return "No error details returned.";

            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                if (doc.RootElement.TryGetProperty("error", out var errorObj) &&
                    errorObj.TryGetProperty("message", out var msgProp))
                {
                    return msgProp.GetString() ?? "Unknown Gemini error.";
                }
            }
            catch
            {
                // Ignore JSON parse failure on non-JSON error body
            }

            return rawJson.Length > 200 ? rawJson[..200] + "..." : rawJson;
        }

        private static string? ExtractAnswerText(JsonElement root)
        {
            if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
                return null;

            var firstCandidate = candidates[0];
            if (!firstCandidate.TryGetProperty("content", out var content) ||
                !content.TryGetProperty("parts", out var parts) ||
                parts.GetArrayLength() == 0)
                return null;

            var sb = new StringBuilder();
            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("text", out var textProp))
                {
                    sb.Append(textProp.GetString());
                }
            }

            return sb.Length > 0 ? sb.ToString() : null;
        }
    }
}