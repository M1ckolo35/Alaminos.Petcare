using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace MyPetcare.Services;

public class EmailService : IEmailService
{
    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;

    public EmailService(HttpClient httpClient, IConfiguration configuration)
    {
        _httpClient = httpClient;
        _configuration = configuration;
    }

    public Task SendBookingConfirmedEmailAsync(
        string toEmail,
        string clientName,
        string petName,
        string serviceName,
        DateTime appointmentDate,
        string? address = null,
        string? remarks = null)
    {
        var subject = "Appointment Confirmed - MyPetcare";
        var body =
            $"Hello {clientName},\n\n" +
            $"Your appointment for {petName} ({serviceName}) on {appointmentDate:MMMM dd, yyyy 'at' hh:mm tt} has been confirmed.\n" +
            (string.IsNullOrWhiteSpace(address) ? "" : $"Location: {address}\n") +
            (string.IsNullOrWhiteSpace(remarks) ? "" : $"Remarks: {remarks}\n") +
            "\nThank you for trusting MyPetcare.";

        return SendEmailAsync(toEmail, subject, body);
    }

    public Task SendBookingRejectedEmailAsync(
        string toEmail,
        string clientName,
        string petName,
        string serviceName,
        DateTime appointmentDate,
        string? address = null,
        string? remarks = null)
    {
        var subject = "Appointment Update: Not Approved - MyPetcare";
        var body =
            $"Hello {clientName},\n\n" +
            $"Unfortunately, your appointment for {petName} ({serviceName}) on {appointmentDate:MMMM dd, yyyy 'at' hh:mm tt} could not be approved.\n" +
            (string.IsNullOrWhiteSpace(address) ? "" : $"Location: {address}\n") +
            (string.IsNullOrWhiteSpace(remarks) ? "" : $"Remarks: {remarks}\n") +
            "\nPlease book another available schedule at your convenience.";

        return SendEmailAsync(toEmail, subject, body);
    }

    public Task SendBookingCompletedEmailAsync(
        string toEmail,
        string clientName,
        string petName,
        string serviceName,
        DateTime appointmentDate,
        string? address = null,
        string? remarks = null)
    {
        var subject = "Appointment Completed - MyPetcare";
        var body =
            $"Hello {clientName},\n\n" +
            $"Your appointment for {petName} ({serviceName}) on {appointmentDate:MMMM dd, yyyy 'at' hh:mm tt} has been marked as completed.\n" +
            (string.IsNullOrWhiteSpace(address) ? "" : $"Location: {address}\n") +
            (string.IsNullOrWhiteSpace(remarks) ? "" : $"Remarks: {remarks}\n") +
            "\nThank you for trusting MyPetcare.";

        return SendEmailAsync(toEmail, subject, body);
    }

    private async Task SendEmailAsync(string toEmail, string subject, string body)
    {
        var apiKey = _configuration["Brevo:ApiKey"] ?? Environment.GetEnvironmentVariable("BREVO_API_KEY");
        var senderEmail = _configuration["Brevo:SenderEmail"] ?? Environment.GetEnvironmentVariable("BREVO_SENDER_EMAIL");
        var senderName = _configuration["Brevo:SenderName"] ?? Environment.GetEnvironmentVariable("BREVO_SENDER_NAME") ?? "MyPetcare";

        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(senderEmail))
            throw new InvalidOperationException("Missing Brevo API key or sender email configuration.");

        var payload = new
        {
            sender = new { name = senderName, email = senderEmail },
            to = new[] { new { email = toEmail } },
            subject,
            textContent = body
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation("api-key", apiKey);
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await _httpClient.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            var errorText = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException($"Brevo email send failed ({(int)response.StatusCode}): {errorText}");
        }
    }
}