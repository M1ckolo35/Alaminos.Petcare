using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace MyPetcare.Services
{
    public class SmtpSettings
    {
        public string Host { get; set; } = string.Empty;
        public int Port { get; set; } = 587;
        public bool EnableSsl { get; set; } = true;
        public string SenderEmail { get; set; } = string.Empty;
        public string SenderName { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public string AppPassword { get; set; } = string.Empty;
    }

    public interface IEmailService
    {
        Task SendBookingConfirmedEmailAsync(string toEmail, string clientName, string petName, string service, DateTime appointmentDate);
    }

    public class EmailService : IEmailService
    {
        private readonly SmtpSettings _smtp;

        public EmailService(IOptions<SmtpSettings> smtpOptions)
        {
            _smtp = smtpOptions.Value;
        }

        public async Task SendBookingConfirmedEmailAsync(string toEmail, string clientName, string petName, string service, DateTime appointmentDate)
        {
            if (string.IsNullOrWhiteSpace(toEmail))
                return;

            using var client = new SmtpClient(_smtp.Host, _smtp.Port)
            {
                EnableSsl = _smtp.EnableSsl,
                Credentials = new NetworkCredential(_smtp.Username, _smtp.AppPassword)
            };

            string body = $@"
                <div style='font-family: Arial, sans-serif; line-height: 1.5; color: #1e293b;'>
                    <h2 style='color: #0284c7; margin-bottom: 8px;'>Appointment Confirmed</h2>
                    <p>Hi <strong>{WebUtility.HtmlEncode(clientName)}</strong>,</p>
                    <p>Your pet clinic appointment has been <strong>confirmed</strong>:</p>
                    <ul>
                        <li><strong>Pet:</strong> {WebUtility.HtmlEncode(petName)}</li>
                        <li><strong>Service:</strong> {WebUtility.HtmlEncode(service)}</li>
                        <li><strong>Schedule:</strong> {appointmentDate:MMM dd, yyyy - hh:mm tt}</li>
                    </ul>
                    <p>Please arrive a few minutes early.</p>
                    <p style='color: #64748b; font-size: 12px;'>{WebUtility.HtmlEncode(_smtp.SenderName)}</p>
                </div>";

            var mail = new MailMessage
            {
                From = new MailAddress(_smtp.SenderEmail, _smtp.SenderName),
                Subject = $"Appointment Confirmed for {petName}",
                Body = body,
                IsBodyHtml = true
            };
            mail.To.Add(toEmail);

            await client.SendMailAsync(mail);
        }
    }
}