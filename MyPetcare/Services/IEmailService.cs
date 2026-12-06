namespace MyPetcare.Services;

public interface IEmailService
{
    Task SendBookingConfirmedEmailAsync(
        string toEmail,
        string clientName,
        string petName,
        string serviceName,
        DateTime appointmentDate,
        string? address = null,
        string? remarks = null);

    Task SendBookingRejectedEmailAsync(
        string toEmail,
        string clientName,
        string petName,
        string serviceName,
        DateTime appointmentDate,
        string? address = null,
        string? remarks = null);

    Task SendBookingCompletedEmailAsync(
        string toEmail,
        string clientName,
        string petName,
        string serviceName,
        DateTime appointmentDate,
        string? address = null,
        string? remarks = null);
}
