
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MyPetcare.Data;
using MyPetcare.Models;

namespace MyPetcare.Services;

public class AppointmentService
{
    private readonly ApplicationDbContext _db;
    private readonly IEmailService _emailService;
    private readonly ILogger<AppointmentService> _logger;

    public AppointmentService(
        ApplicationDbContext db,
        IEmailService emailService,
        ILogger<AppointmentService> logger)
    {
        _db = db;
        _emailService = emailService;
        _logger = logger;
    }

    public async Task<bool> UpdateAppointmentStatusAsync(
        int appointmentId,
        string newStatus,
        string? notes = null,
        string? clientEmail = null,
        string? clientName = null,
        string? petName = null,
        string? serviceName = null,
        string? address = null,
        string changedBy = "Admin")
    {
        string normalizedStatus = NormalizeStatus(newStatus);

        if (string.IsNullOrWhiteSpace(normalizedStatus))
            return false;

        var appointment = await _db.Appointments
            .FirstOrDefaultAsync(a => a.Id == appointmentId);

        if (appointment == null)
            return false;

        string previousStatus = NormalizeStatus(appointment.Status);

        if (string.Equals(
            previousStatus,
            normalizedStatus,
            StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string reason = notes?.Trim() ?? string.Empty;
        DateTime previousDate = appointment.AppointmentDate;

        appointment.Status = normalizedStatus;

        if (!string.IsNullOrWhiteSpace(reason))
            appointment.Reason = reason;

        _db.AppointmentStatusHistories.Add(
            new AppointmentStatusHistory
            {
                AppointmentId = appointment.Id,
                PreviousStatus = previousStatus,
                NewStatus = normalizedStatus,
                PreviousAppointmentDate = previousDate,
                NewAppointmentDate = appointment.AppointmentDate,
                Reason = reason,
                ChangedBy = string.IsNullOrWhiteSpace(changedBy)
                    ? "System"
                    : changedBy.Trim(),
                ChangedAtUtc = DateTime.UtcNow
            });

        await _db.SaveChangesAsync();

        string email = string.IsNullOrWhiteSpace(clientEmail)
            ? appointment.ClientEmail?.Trim() ?? string.Empty
            : clientEmail.Trim();

        if (string.IsNullOrWhiteSpace(email))
        {
            _logger.LogWarning(
                "Appointment {AppointmentId} updated to {Status}, but client email is missing.",
                appointmentId,
                normalizedStatus);

            return true;
        }

        string safeClient = string.IsNullOrWhiteSpace(clientName)
            ? appointment.ClientName
            : clientName.Trim();

        string safePet = string.IsNullOrWhiteSpace(petName)
            ? appointment.PetName
            : petName.Trim();

        string safeService = string.IsNullOrWhiteSpace(serviceName)
            ? appointment.Service
            : serviceName.Trim();

        string safeAddress = string.IsNullOrWhiteSpace(address)
            ? appointment.Address
            : address.Trim();

        try
        {
            switch (normalizedStatus)
            {
                case "Confirmed":
                    await _emailService.SendBookingConfirmedEmailAsync(
                        email, safeClient, safePet, safeService,
                        appointment.AppointmentDate, safeAddress, notes);
                    break;

                case "Rejected":
                    await _emailService.SendBookingRejectedEmailAsync(
                        email, safeClient, safePet, safeService,
                        appointment.AppointmentDate, safeAddress, notes);
                    break;

                case "Completed":
                    await _emailService.SendBookingCompletedEmailAsync(
                        email, safeClient, safePet, safeService,
                        appointment.AppointmentDate, safeAddress, notes);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to send {Status} email to {ClientEmail} for Appointment {AppointmentId}.",
                normalizedStatus,
                email,
                appointmentId);
        }

        return true;
    }

    private static string NormalizeStatus(string? status)
    {
        string trimmed = (status ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(trimmed))
            return string.Empty;

        return trimmed.ToLowerInvariant() switch
        {
            "pending" => "Pending",
            "confirm" or "confirmed" or "approved" => "Confirmed",
            "reject" or "rejected" => "Rejected",
            "complete" or "completed" => "Completed",
            "cancel" or "cancelled" or "canceled" => "Cancelled",
            "reschedule" or "rescheduled" => "Rescheduled",
            "due" or "past due" => "Due",
            _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(
                trimmed.ToLowerInvariant())
        };
    }
}
