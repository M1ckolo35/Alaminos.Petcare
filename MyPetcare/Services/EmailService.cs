using System.Net;
using System.Text;
using System.Text.Json;

namespace MyPetcare.Services
{
    public enum BookingEmailStatus
    {
        Confirmed,
        Rejected,
        Completed,
        Cancelled,
        Rescheduled
    }

    public interface IEmailService
    {
        Task SendBookingConfirmedEmailAsync(
            string toEmail,
            string clientName,
            string petName,
            string service,
            DateTime appointmentDate,
            string? address = null,
            string? remarks = null);

        Task SendBookingRejectedEmailAsync(
            string toEmail,
            string clientName,
            string petName,
            string service,
            DateTime appointmentDate,
            string? address = null,
            string? remarks = null);

        Task SendBookingCompletedEmailAsync(
            string toEmail,
            string clientName,
            string petName,
            string service,
            DateTime appointmentDate,
            string? address = null,
            string? remarks = null);

        Task SendAppointmentStatusEmailAsync(
            BookingEmailStatus status,
            string toEmail,
            string clientName,
            string petName,
            string service,
            DateTime appointmentDate,
            string? address = null,
            string? remarks = null,
            CancellationToken cancellationToken = default);
    }

    public class EmailService : IEmailService
    {
        private const string BrevoSendEmailUrl = "https://api.brevo.com/v3/smtp/email";

        private readonly IConfiguration _configuration;
        private readonly HttpClient _httpClient;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        public EmailService(IConfiguration configuration, HttpClient? httpClient = null)
        {
            _configuration = configuration;
            _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        }

        public Task SendBookingConfirmedEmailAsync(
            string toEmail,
            string clientName,
            string petName,
            string service,
            DateTime appointmentDate,
            string? address = null,
            string? remarks = null) =>
            SendAppointmentStatusEmailAsync(
                BookingEmailStatus.Confirmed,
                toEmail,
                clientName,
                petName,
                service,
                appointmentDate,
                address,
                remarks);

        public Task SendBookingRejectedEmailAsync(
            string toEmail,
            string clientName,
            string petName,
            string service,
            DateTime appointmentDate,
            string? address = null,
            string? remarks = null) =>
            SendAppointmentStatusEmailAsync(
                BookingEmailStatus.Rejected,
                toEmail,
                clientName,
                petName,
                service,
                appointmentDate,
                address,
                remarks);

        public Task SendBookingCompletedEmailAsync(
            string toEmail,
            string clientName,
            string petName,
            string service,
            DateTime appointmentDate,
            string? address = null,
            string? remarks = null) =>
            SendAppointmentStatusEmailAsync(
                BookingEmailStatus.Completed,
                toEmail,
                clientName,
                petName,
                service,
                appointmentDate,
                address,
                remarks);

        public async Task SendAppointmentStatusEmailAsync(
            BookingEmailStatus status,
            string toEmail,
            string clientName,
            string petName,
            string service,
            DateTime appointmentDate,
            string? address = null,
            string? remarks = null,
            CancellationToken cancellationToken = default)
        {
            string normalizedEmail = (toEmail ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(normalizedEmail) || !IsValidEmail(normalizedEmail))
                return;

            string apiKey = (_configuration["Brevo:ApiKey"] ?? string.Empty).Trim();
            string senderEmail = (_configuration["Brevo:SenderEmail"] ?? string.Empty).Trim();
            string senderName = (_configuration["Brevo:SenderName"] ?? "MyPetcare").Trim();

            if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(senderEmail))
                throw new InvalidOperationException("Brevo:ApiKey or Brevo:SenderEmail is missing in configuration.");

            string safeClientName = string.IsNullOrWhiteSpace(clientName) ? "Pet Owner" : clientName.Trim();
            string safePetName = string.IsNullOrWhiteSpace(petName) ? "your pet" : petName.Trim();
            string safeService = string.IsNullOrWhiteSpace(service) ? "Veterinary Service" : service.Trim();
            string safeAddress = (address ?? string.Empty).Trim();
            string safeRemarks = (remarks ?? string.Empty).Trim();
            string formattedSchedule = appointmentDate.ToString("MMM dd, yyyy - hh:mm tt");

            var template = BuildTemplate(
                status,
                safeClientName,
                safePetName,
                safeService,
                formattedSchedule,
                safeAddress,
                safeRemarks,
                senderName);

            var payload = new
            {
                sender = new { name = senderName, email = senderEmail },
                to = new[] { new { email = normalizedEmail, name = safeClientName } },
                subject = template.Subject,
                htmlContent = template.HtmlBody,
                textContent = template.PlainTextBody
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, BrevoSendEmailUrl);
            request.Headers.Add("api-key", apiKey);
            request.Content = new StringContent(
                JsonSerializer.Serialize(payload, JsonOptions),
                Encoding.UTF8,
                "application/json");

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                string responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new HttpRequestException($"Brevo API error ({(int)response.StatusCode}): {responseBody}");
            }
        }

        private static bool IsValidEmail(string email)
        {
            int atIndex = email.IndexOf('@');
            if (atIndex <= 0 || atIndex != email.LastIndexOf('@'))
                return false;

            string domain = email[(atIndex + 1)..];
            return domain.Contains('.') && !domain.StartsWith('.') && !domain.EndsWith('.');
        }

        private static (string Subject, string HtmlBody, string PlainTextBody) BuildTemplate(
            BookingEmailStatus status,
            string clientName,
            string petName,
            string service,
            string formattedSchedule,
            string address,
            string remarks,
            string senderName)
        {
            (string subject, string heading, string accentColor, string leadText, string footerNote) = status switch
            {
                BookingEmailStatus.Confirmed => (
                    $"Appointment Confirmed for {petName}",
                    "Appointment Confirmed",
                    "#0284c7",
                    "Your pet clinic appointment has been <strong>confirmed</strong>:",
                    "Please arrive a few minutes early before your scheduled time."
                ),
                BookingEmailStatus.Rejected => (
                    $"Appointment Rejected for {petName}",
                    "Appointment Rejected",
                    "#dc2626",
                    "Unfortunately, your pet clinic appointment request was <strong>rejected</strong>:",
                    "You may submit a new appointment request or contact the clinic for assistance."
                ),
                BookingEmailStatus.Completed => (
                    $"Appointment Completed for {petName}",
                    "Appointment Completed",
                    "#16a34a",
                    "Your pet clinic appointment has been marked as <strong>completed</strong>:",
                    "Thank you for trusting us with your pet's care."
                ),
                BookingEmailStatus.Cancelled => (
                    $"Appointment Cancelled for {petName}",
                    "Appointment Cancelled",
                    "#d97706",
                    "Your pet clinic appointment has been <strong>cancelled</strong>:",
                    "If you still need care for your pet, feel free to book a new schedule anytime."
                ),
                BookingEmailStatus.Rescheduled => (
                    $"Appointment Rescheduled for {petName}",
                    "Appointment Rescheduled",
                    "#7c3aed",
                    "Your pet clinic appointment has been <strong>rescheduled</strong>:",
                    "Please review the updated schedule and arrive a few minutes early."
                ),
                _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
            };

            string encName = WebUtility.HtmlEncode(clientName);
            string encPet = WebUtility.HtmlEncode(petName);
            string encService = WebUtility.HtmlEncode(service);
            string encSchedule = WebUtility.HtmlEncode(formattedSchedule);
            string encSender = WebUtility.HtmlEncode(senderName);

            string addressHtml = string.IsNullOrWhiteSpace(address)
                ? string.Empty
                : $"<li><strong>Address:</strong> {WebUtility.HtmlEncode(address)}</li>";

            string remarksHtml = string.IsNullOrWhiteSpace(remarks)
                ? string.Empty
                : $"<li><strong>Remarks:</strong> {WebUtility.HtmlEncode(remarks)}</li>";

            string htmlBody = $@"
                <div style='font-family: ""Plus Jakarta Sans"", Arial, sans-serif; line-height: 1.55; color: #1e293b; max-width: 520px;'>
                    <h2 style='color: {accentColor}; margin-bottom: 8px;'>{heading}</h2>
                    <p>Hi <strong>{encName}</strong>,</p>
                    <p>{leadText}</p>
                    <ul style='padding-left: 18px; margin: 12px 0;'>
                        <li><strong>Pet:</strong> {encPet}</li>
                        <li><strong>Service:</strong> {encService}</li>
                        <li><strong>Schedule:</strong> {encSchedule}</li>
                        {addressHtml}
                        {remarksHtml}
                    </ul>
                    <p>{WebUtility.HtmlEncode(footerNote)}</p>
                    <p style='color: #64748b; font-size: 12px; margin-top: 18px;'>{encSender}</p>
                </div>";

            var textBuilder = new StringBuilder();
            textBuilder.AppendLine($"Hi {clientName},");
            textBuilder.AppendLine();
            textBuilder.AppendLine($"{heading} ({service}):");
            textBuilder.AppendLine($"- Pet: {petName}");
            textBuilder.AppendLine($"- Service: {service}");
            textBuilder.AppendLine($"- Schedule: {formattedSchedule}");
            if (!string.IsNullOrWhiteSpace(address))
                textBuilder.AppendLine($"- Address: {address}");
            if (!string.IsNullOrWhiteSpace(remarks))
                textBuilder.AppendLine($"- Remarks: {remarks}");
            textBuilder.AppendLine();
            textBuilder.AppendLine(footerNote);
            textBuilder.AppendLine($"- {senderName}");

            return (subject, htmlBody, textBuilder.ToString());
        }
    }
}