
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
        var normalizedStatus = NormalizeStatus(newStatus);

        if (string.IsNullOrWhiteSpace(normalizedStatus))
            return false;

        var appointment = await _db.Appointments
            .FirstOrDefaultAsync(a => a.Id == appointmentId);

        if (appointment == null)
            return false;

        var previousStatus = NormalizeStatus(appointment.Status);

        if (string.Equals(
            previousStatus,
            normalizedStatus,
            StringComparison.OrdinalIgnoreCase))
            return true;

        var previousDate = appointment.AppointmentDate;
        var reason = notes?.Trim() ?? string.Empty;

        // Update the current appointment.
        appointment.Status = normalizedStatus;

        // Preserve an existing reason if no new reason was supplied.
        if (!string.IsNullOrWhiteSpace(reason))
            appointment.Reason = reason;

        // Record every actual status change.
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

        // Save status, reason, and history together.
        await _db.SaveChangesAsync();

        var email = string.IsNullOrWhiteSpace(clientEmail)
            ? appointment.ClientEmail?.Trim()
            : clientEmail.Trim();

        if (string.IsNullOrWhiteSpace(email))
        {
            _logger.LogWarning(
                "Appointment {AppointmentId} updated to {Status}, but client email is missing.",
                appointmentId,
                normalizedStatus);

            return true;
        }

        var safeClient = string.IsNullOrWhiteSpace(clientName)
            ? appointment.ClientName
            : clientName.Trim();

        var safePet = string.IsNullOrWhiteSpace(petName)
            ? appointment.PetName
            : petName.Trim();

        var safeService = string.IsNullOrWhiteSpace(serviceName)
            ? appointment.Service
            : serviceName.Trim();

        var safeAddress = string.IsNullOrWhiteSpace(address)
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
        var trimmed = (status ?? string.Empty).Trim();

        if (string.IsNullOrEmpty(trimmed))
            return string.Empty;

        return trimmed.ToLowerInvariant() switch
        {
            "pending" => "Pending",
            "confirmed" or "approved" => "Confirmed",
            "rejected" => "Rejected",
            "completed" => "Completed",
            "cancelled" or "canceled" => "Cancelled",
            "rescheduled" => "Rescheduled",
            _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(
                trimmed.ToLowerInvariant())
        };
    }
}
