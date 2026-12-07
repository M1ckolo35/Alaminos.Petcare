using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyPetcare.Data;
using MyPetcare.Models;
using MyPetcare.Services;

namespace MyPetcare.Controllers
{
    public class CreateClientAppointmentRequest
    {
        public string? ClientName { get; set; }
        public string? ClientEmail { get; set; }
        public string? OwnerAddress { get; set; }
        public string? Address { get; set; }
        public string PetName { get; set; } = string.Empty;
        public string? Species { get; set; }
        public string? PetPhotoData { get; set; }
        public string? PhotoData { get; set; }
        public string Service { get; set; } = string.Empty;
        public DateTime AppointmentDate { get; set; }
    }

    public class ConfirmAppointmentRequest
    {
        public string Id { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? Remarks { get; set; }
        public string? Reason { get; set; }
    }

    public class RescheduleAppointmentRequest
    {
        public string Id { get; set; } = string.Empty;
        public DateTime AppointmentDate { get; set; }
        public string? Reason { get; set; }
        public string? Remarks { get; set; }
    }

    public class ArchiveAppointmentRequest
    {
        public string Id { get; set; } = string.Empty;
        public string? ClientName { get; set; }
        public string? PetName { get; set; }
        public string? Service { get; set; }
        public string? FinalStatus { get; set; }
    }

    public class EmployeeRoleRequest
    {
        public string Email { get; set; } = string.Empty;
        public string Role { get; set; } = "Editor"; // "SuperAdmin" or "Editor"
        public bool HasDashboardAccess { get; set; } = true;
    }

    public class EmployeeActivityLogRequest
    {
        public string? ActorName { get; set; }
        public string? ActorEmail { get; set; }
        public string? Role { get; set; }
        public string Action { get; set; } = string.Empty;
        public string? Target { get; set; }
        public string? Details { get; set; }
    }

    public class CreateEmployeeRequest
    {
        public string FullName { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string Role { get; set; } = "Editor";
        public bool HasDashboardAccess { get; set; } = true;
    }

    public class DeleteEmployeeRequest
    {
        public string Email { get; set; } = string.Empty;
    }

    public class AdminPresencePing
    {
        public string? Name { get; set; }
        public string? Email { get; set; }
    }

    public class ActiveAdminInfo
    {
        public string Key { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Role { get; set; } = "Admin";
        public DateTime LastSeenUtc { get; set; }
    }

    public class AdminController : Controller
    {
        private const int SlotGapMinutes = 60;
        private static readonly TimeSpan OnlineTimeout = TimeSpan.FromSeconds(45);
        private static readonly ConcurrentDictionary<string, ActiveAdminInfo> _activeAdmins = new();

        private readonly ApplicationDbContext _context;
        private readonly IEmailService _emailService;

        public AdminController(ApplicationDbContext context, IEmailService emailService)
        {
            _context = context;
            _emailService = emailService;
        }

        public static List<ActiveAdminInfo> GetCurrentOnlineAdmins()
        {
            DateTime cutoff = DateTime.UtcNow - OnlineTimeout;
            foreach (var entry in _activeAdmins)
            {
                if (entry.Value.LastSeenUtc < cutoff)
                {
                    _activeAdmins.TryRemove(entry.Key, out _);
                }
            }

            return _activeAdmins.Values
                .Where(a => a.LastSeenUtc >= cutoff)
                .OrderBy(a => a.Name)
                .ToList();
        }

        public async Task<IActionResult> Dashboard()
        {
            RegisterAdminSessionPresence();

            var appointments = await _context.Appointments
                .OrderByDescending(a => a.Id)
                .ToListAsync();

            ViewBag.Appointments = appointments;
            ViewBag.OnlineAdmins = GetCurrentOnlineAdmins();

            var healthRecords = await _context.PetHealthRecords.ToListAsync();
            ViewBag.HealthRecords = healthRecords;

            var currentRole = HttpContext.Session.GetString("UserRole")
                              ?? User?.FindFirst(ClaimTypes.Role)?.Value
                              ?? "SuperAdmin";
            ViewBag.CurrentUserRole = currentRole;
            ViewBag.CurrentUserEmail = HttpContext.Session.GetString("UserEmail")
                                       ?? User?.FindFirst(ClaimTypes.Email)?.Value
                                       ?? string.Empty;
            ViewBag.CurrentUserName = HttpContext.Session.GetString("UserName")
                                      ?? User?.FindFirst(ClaimTypes.Name)?.Value
                                      ?? string.Empty;

            var users = await _context.Users.ToListAsync();
            ViewBag.Users = users;
            return View(users);
        }

        [HttpGet]
        public async Task<IActionResult> GetAppointments()
        {
            var appointments = await _context.Appointments
                .AsNoTracking()
                .OrderByDescending(a => a.Id)
                .ToListAsync();

            var appointmentIds = appointments.Select(a => a.Id).ToList();
            var historyRows = await _context.AppointmentStatusHistories
                .AsNoTracking()
                .Where(h => appointmentIds.Contains(h.AppointmentId))
                .OrderBy(h => h.ChangedAtUtc)
                .ToListAsync();
            var historyByAppointment = historyRows.GroupBy(h => h.AppointmentId)
                .ToDictionary(g => g.Key, g => g.Select(h => new
                {
                    previousStatus = h.PreviousStatus,
                    newStatus = h.NewStatus,
                    previousAppointmentDate = h.PreviousAppointmentDate,
                    newAppointmentDate = h.NewAppointmentDate,
                    reason = h.Reason,
                    changedBy = h.ChangedBy,
                    changedAtUtc = h.ChangedAtUtc
                }).ToList());

            var result = appointments.Select(a => new
            {
                id = a.Id.ToString(),
                clientName = a.ClientName ?? string.Empty,
                clientEmail = a.ClientEmail ?? string.Empty,
                petName = a.PetName ?? string.Empty,
                petPhoto = a.PetPhoto ?? string.Empty,
                petPhotoData = a.PetPhoto ?? string.Empty,
                photoData = a.PetPhoto ?? string.Empty,
                service = a.Service ?? string.Empty,
                appointmentDate = FormatAppointmentDateUtc(a.AppointmentDate),
                rawDate = FormatAppointmentDateUtc(a.AppointmentDate),
                reason = a.Reason ?? string.Empty,
                address = a.Address ?? string.Empty,
                status = a.Status ?? "Pending",
                isDue = !IsTerminalAppointmentStatus(a.Status) && a.AppointmentDate <= DateTime.UtcNow,
                dueAtUtc = a.AppointmentDate <= DateTime.UtcNow
                    ? DateTime.SpecifyKind(a.AppointmentDate, DateTimeKind.Utc).ToString("o")
                    : null,
                appointmentHistory = historyByAppointment.TryGetValue(a.Id, out var history) ? history.Cast<object>() : Enumerable.Empty<object>()
            });

            return Ok(result);
        }

        [HttpPost]
        public async Task<IActionResult> CreateClientAppointment([FromBody] CreateClientAppointmentRequest? req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.PetName) || string.IsNullOrWhiteSpace(req.Service))
                return BadRequest(new { success = false, message = "Pet name and service are required." });

            if (req.AppointmentDate == default)
                return BadRequest(new { success = false, message = "Valid appointment date and time is required." });

            string sessionEmail = HttpContext.Session.GetString("UserEmail") ?? string.Empty;
            string sessionName = HttpContext.Session.GetString("UserName") ?? string.Empty;

            var signedInUser = !string.IsNullOrWhiteSpace(sessionEmail)
                ? await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email.ToLower() == sessionEmail.Trim().ToLower())
                : null;

            if (signedInUser != null && signedInUser.IsSuspended)
            {
                return StatusCode(403, new
                {
                    success = false,
                    suspended = true,
                    message = "Your account is currently suspended. New bookings are disabled."
                });
            }

            string resolvedClientName = !string.IsNullOrWhiteSpace(signedInUser?.FullName)
                ? signedInUser.FullName.Trim()
                : (!string.IsNullOrWhiteSpace(sessionName)
                    ? sessionName.Trim()
                    : (!string.IsNullOrWhiteSpace(req.ClientName) ? req.ClientName.Trim() : "Pet Owner"));

            string resolvedEmail = !string.IsNullOrWhiteSpace(signedInUser?.Email)
                ? signedInUser.Email.Trim()
                : (!string.IsNullOrWhiteSpace(sessionEmail) ? sessionEmail.Trim() : (req.ClientEmail ?? string.Empty).Trim());

            string resolvedAddress = (req.OwnerAddress ?? req.Address ?? string.Empty).Trim();
            string resolvedPhoto = (req.PetPhotoData ?? req.PhotoData ?? string.Empty).Trim();

            DateTime targetUtc = ConvertAppointmentDateToUtc(req.AppointmentDate);

            DateTime windowStart = targetUtc.AddMinutes(-SlotGapMinutes);
            DateTime windowEnd = targetUtc.AddMinutes(SlotGapMinutes);

            var nearby = await _context.Appointments
                .AsNoTracking()
                .Where(a => a.AppointmentDate > windowStart && a.AppointmentDate < windowEnd)
                .OrderBy(a => a.AppointmentDate)
                .ToListAsync();

            var conflict = nearby.FirstOrDefault(a =>
            {
                string st = (a.Status ?? "PENDING").Trim().ToUpperInvariant();
                return st is not ("CANCELLED" or "CANCELED" or "REJECTED")
                       && Math.Abs((a.AppointmentDate - targetUtc).TotalMinutes) < SlotGapMinutes;
            });

            if (conflict != null)
            {
                DateTime nextAvailable = conflict.AppointmentDate.AddMinutes(SlotGapMinutes);
                return Ok(new
                {
                    success = false,
                    message = $"Time slot conflict: reserved by {conflict.ClientName} ({conflict.PetName}) at {conflict.AppointmentDate:hh:mm tt}. Next available slot is {nextAvailable:hh:mm tt}."
                });
            }

            var appt = new AppointmentModel
            {
                ClientName = resolvedClientName,
                ClientEmail = resolvedEmail,
                PetName = req.PetName.Trim(),
                Service = req.Service.Trim(),
                Address = resolvedAddress,
                PetPhoto = resolvedPhoto,
                AppointmentDate = targetUtc,
                Status = "PENDING",
                Reason = string.Empty
            };

            _context.Appointments.Add(appt);
            await _context.SaveChangesAsync();
            _context.AppointmentStatusHistories.Add(new AppointmentStatusHistory
            {
                AppointmentId = appt.Id,
                PreviousStatus = string.Empty,
                NewStatus = "PENDING",
                NewAppointmentDate = appt.AppointmentDate,
                Reason = "Appointment booked by client.",
                ChangedBy = resolvedEmail.Length > 0 ? resolvedEmail : resolvedClientName,
                ChangedAtUtc = DateTime.UtcNow
            });
            await _context.SaveChangesAsync();

            return Ok(new
            {
                success = true,
                appointment = new
                {
                    id = appt.Id.ToString(),
                    clientName = appt.ClientName,
                    clientEmail = resolvedEmail,
                    address = resolvedAddress,
                    petName = appt.PetName,
                    petPhoto = resolvedPhoto,
                    petPhotoData = resolvedPhoto,
                    photoData = resolvedPhoto,
                    service = appt.Service,
                    appointmentDate = FormatAppointmentDateUtc(appt.AppointmentDate),
                    rawDate = FormatAppointmentDateUtc(appt.AppointmentDate),
                    reason = appt.Reason,
                    status = appt.Status
                }
            });
        }

        [HttpPost]
        public async Task<IActionResult> RescheduleAppointment(
            [FromBody] RescheduleAppointmentRequest? req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Id))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Appointment ID is required."
                });
            }

            if (req.AppointmentDate == default)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "A valid new appointment date is required."
                });
            }

            if (!int.TryParse(req.Id, out int appointmentId))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Invalid appointment ID."
                });
            }

            var appointment = await _context.Appointments
                .FirstOrDefaultAsync(a => a.Id == appointmentId);

            if (appointment == null)
            {
                return NotFound(new
                {
                    success = false,
                    message = "Appointment not found in the database. No changes were saved."
                });
            }

            DateTime newDateUtc = ConvertAppointmentDateToUtc(req.AppointmentDate);

            DateTime windowStart = newDateUtc.AddMinutes(-SlotGapMinutes);
            DateTime windowEnd = newDateUtc.AddMinutes(SlotGapMinutes);

            var nearbyAppointments = await _context.Appointments
                .AsNoTracking()
                .Where(a =>
                    a.Id != appointment.Id &&
                    a.AppointmentDate > windowStart &&
                    a.AppointmentDate < windowEnd)
                .ToListAsync();

            var conflict = nearbyAppointments.FirstOrDefault(a =>
            {
                string status = (a.Status ?? "PENDING").Trim().ToUpperInvariant();

                return status is not ("CANCELLED" or "CANCELED" or "REJECTED")
                    && Math.Abs((a.AppointmentDate - newDateUtc).TotalMinutes) < SlotGapMinutes;
            });

            if (conflict != null)
            {
                return Conflict(new
                {
                    success = false,
                    message = $"That time slot is unavailable because it is reserved by {conflict.ClientName} for {conflict.PetName}."
                });
            }

            var previousDate = appointment.AppointmentDate;
            var previousStatus = appointment.Status ?? "PENDING";
            var rescheduleReason = (req.Reason ?? req.Remarks ?? string.Empty).Trim();

            appointment.AppointmentDate = newDateUtc;
            appointment.Status = "RESCHEDULED";
            appointment.Reason = rescheduleReason;

            _context.AppointmentStatusHistories.Add(new AppointmentStatusHistory
            {
                AppointmentId = appointment.Id,
                PreviousStatus = previousStatus,
                NewStatus = "RESCHEDULED",
                PreviousAppointmentDate = previousDate,
                NewAppointmentDate = newDateUtc,
                Reason = rescheduleReason,
                ChangedBy = HttpContext.Session.GetString("UserEmail") ?? "Client",
                ChangedAtUtc = DateTime.UtcNow
            });
            await _context.SaveChangesAsync();

            await WriteActivityLogAsync(
                action: "Appointment Rescheduled",
                target: $"#APT-{appointment.Id}",
                details: appointment.Reason
            );

            return Ok(new
            {
                success = true,
                id = appointment.Id.ToString(),
                clientName = appointment.ClientName,
                petName = appointment.PetName,
                service = appointment.Service,
                appointmentDate = FormatAppointmentDateUtc(appointment.AppointmentDate),
                rawDate = FormatAppointmentDateUtc(appointment.AppointmentDate),
                status = appointment.Status,
                reason = appointment.Reason,
                message = "Appointment successfully rescheduled."
            });
        }

        [HttpPost]
        public IActionResult Heartbeat([FromBody] AdminPresencePing? req)
        {
            RegisterAdminSessionPresence(req?.Name, req?.Email);
            var online = GetCurrentOnlineAdmins();
            return Ok(new { success = true, count = online.Count, onlineAdmins = online });
        }

        [HttpGet]
        public IActionResult OnlineAdmins()
        {
            var online = GetCurrentOnlineAdmins();
            return Ok(new { success = true, count = online.Count, onlineAdmins = online });
        }

        [HttpGet]
        public IActionResult GetOnlineAdmins()
        {
            var online = GetCurrentOnlineAdmins();
            return Json(new { success = true, count = online.Count, onlineAdmins = online });
        }

        [HttpPost]
        public async Task<IActionResult> SavePetHealthRecord([FromBody] PetHealthRecord model)
        {
            try
            {
                if (model == null || string.IsNullOrWhiteSpace(model.PetName))
                    return BadRequest(new { success = false, message = "Pet name is required." });

                var existing = await _context.PetHealthRecords
                    .FirstOrDefaultAsync(r =>
                        r.PetName.ToLower() == model.PetName.ToLower() &&
                        (string.IsNullOrEmpty(model.OwnerName) || r.OwnerName.ToLower() == model.OwnerName.ToLower()));

                if (existing != null)
                {
                    existing.HealthStatus = string.IsNullOrWhiteSpace(model.HealthStatus) ? "Healthy" : model.HealthStatus;
                    existing.Diagnosis = model.Diagnosis ?? string.Empty;
                    existing.VaccinesGiven = model.VaccinesGiven ?? string.Empty;
                    existing.WeightKg = model.WeightKg;
                    existing.TreatmentNotes = model.TreatmentNotes ?? string.Empty;
                    existing.NextAppointmentDate = model.NextAppointmentDate;
                    existing.NextAppointmentNotes = model.NextAppointmentNotes ?? string.Empty;
                    CopyOptionalStringProperty(model, existing, "Address");
                    existing.LastUpdated = DateTime.UtcNow;
                }
                else
                {
                    model.HealthStatus = string.IsNullOrWhiteSpace(model.HealthStatus) ? "Healthy" : model.HealthStatus;
                    model.LastUpdated = DateTime.UtcNow;
                    _context.PetHealthRecords.Add(model);
                }

                await _context.SaveChangesAsync();
                var savedId = existing?.Id ?? model.Id;

                await WriteActivityLogAsync(
                    action: "Updated Pet Health",
                    target: model.PetName.Trim(),
                    details: $"Status: {model.HealthStatus}"
                );

                return Ok(new { success = true, id = savedId });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.InnerException?.Message ?? ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> UpdateAppointmentStatus([FromBody] ConfirmAppointmentRequest? req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Id))
            {
                return BadRequest(new { success = false, message = "Appointment ID is required." });
            }

            if (!int.TryParse(req.Id, out int appointmentId))
            {
                return BadRequest(new { success = false, message = "Invalid appointment ID." });
            }

            var appt = await _context.Appointments
                .FirstOrDefaultAsync(a => a.Id == appointmentId);

            if (appt == null)
            {
                return NotFound(new
                {
                    success = false,
                    message = "Appointment not found in the database. No changes were saved."
                });
            }

            string requestedStatus = (req.Status ?? string.Empty).Trim().ToUpperInvariant();
            string canonicalStatus = requestedStatus switch
            {
                "CONFIRM" or "CONFIRMED" or "APPROVE" or "APPROVED" => "CONFIRMED",
                "REJECT" or "REJECTED" => "REJECTED",
                "COMPLETE" or "COMPLETED" or "DONE" => "COMPLETED",
                "CANCEL" or "CANCELLED" or "CANCELED" => "CANCELLED",
                "RESCHEDULE" or "RESCHEDULED" => "RESCHEDULED",
                "DUE" or "PAST DUE" => "DUE",
                "PENDING" => "PENDING",
                _ => string.Empty
            };

            if (string.IsNullOrWhiteSpace(canonicalStatus))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Unsupported appointment status."
                });
            }

            string previousStatus = (appt.Status ?? "PENDING").Trim().ToUpperInvariant();
            string? requestReason = !string.IsNullOrWhiteSpace(req.Remarks)
                ? req.Remarks.Trim()
                : (!string.IsNullOrWhiteSpace(req.Reason) ? req.Reason.Trim() : null);

            // Terminal appointments cannot be reopened by a stale browser tab.
            if (previousStatus == "COMPLETED" && canonicalStatus != "COMPLETED")
            {
                return Conflict(new
                {
                    success = false,
                    message = "This appointment is already completed and cannot be reopened."
                });
            }

            if ((previousStatus is "CANCELLED" or "CANCELED" or "REJECTED") &&
                canonicalStatus is not ("CANCELLED" or "REJECTED"))
            {
                return Conflict(new
                {
                    success = false,
                    message = "This appointment is cancelled or rejected and cannot be reopened."
                });
            }

            if (canonicalStatus == "DUE" && appt.AppointmentDate > DateTime.UtcNow)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "This appointment has not reached its scheduled date and time yet."
                });
            }

            // Idempotent updates avoid duplicate history rows and duplicate emails.
            if (previousStatus == canonicalStatus)
            {
                return Ok(new
                {
                    success = true,
                    id = appt.Id,
                    clientName = appt.ClientName,
                    clientEmail = appt.ClientEmail,
                    petName = appt.PetName,
                    service = appt.Service,
                    appointmentDate = FormatAppointmentDateUtc(appt.AppointmentDate),
                    status = appt.Status,
                    reason = appt.Reason,
                    emailSent = false,
                    message = $"Appointment is already marked {appt.Status}."
                });
            }

            DateTime appointmentDate = appt.AppointmentDate;
            appt.Status = canonicalStatus;
            if (requestReason != null)
            {
                appt.Reason = requestReason;
            }

            _context.AppointmentStatusHistories.Add(new AppointmentStatusHistory
            {
                AppointmentId = appt.Id,
                PreviousStatus = previousStatus,
                NewStatus = canonicalStatus,
                PreviousAppointmentDate = appointmentDate,
                NewAppointmentDate = appointmentDate,
                Reason = requestReason ?? string.Empty,
                ChangedBy = HttpContext.Session.GetString("UserEmail")
                    ?? User?.Identity?.Name
                    ?? "Admin",
                ChangedAtUtc = DateTime.UtcNow
            });

            await _context.SaveChangesAsync();

            await WriteActivityLogAsync(
                action: $"Marked {canonicalStatus}",
                target: $"#APT-{appt.Id}",
                details: requestReason
            );

            bool emailSent = false;
            string emailMessage = string.Empty;

            // Due is a workflow state, not an email confirmation.
            if (canonicalStatus is "CONFIRMED" or "REJECTED" or "COMPLETED")
            {
                string trimmedClientName = (appt.ClientName ?? string.Empty).Trim();
                string? targetEmail = GetOptionalStringProperty(appt, "ClientEmail")
                    ?? GetOptionalStringProperty(appt, "Email");
                string? resolvedAddress = GetOptionalStringProperty(appt, "Address");

                if (string.IsNullOrWhiteSpace(targetEmail) && trimmedClientName.Contains('@'))
                {
                    targetEmail = trimmedClientName;
                }
                else if (string.IsNullOrWhiteSpace(targetEmail) && !string.IsNullOrWhiteSpace(trimmedClientName))
                {
                    var clientUser = await _context.Users
                        .AsNoTracking()
                        .FirstOrDefaultAsync(u =>
                            (u.FullName != null && u.FullName.ToLower() == trimmedClientName.ToLower()) ||
                            (u.Email != null && u.Email.ToLower().StartsWith(trimmedClientName.ToLower() + "@")));

                    resolvedAddress ??= GetOptionalStringProperty(clientUser, "Address");

                    if (!string.IsNullOrWhiteSpace(clientUser?.Email) &&
                        !clientUser.Email.EndsWith("@phone.mypetcare.local", StringComparison.OrdinalIgnoreCase))
                    {
                        targetEmail = clientUser.Email;
                    }
                }

                if (string.IsNullOrWhiteSpace(resolvedAddress) && !string.IsNullOrWhiteSpace(appt.PetName))
                {
                    var petRecord = await _context.PetHealthRecords
                        .AsNoTracking()
                        .FirstOrDefaultAsync(r => r.PetName.ToLower() == appt.PetName.Trim().ToLower());
                    resolvedAddress = GetOptionalStringProperty(petRecord, "Address");
                }

                if (!string.IsNullOrWhiteSpace(targetEmail) && targetEmail.Contains('@'))
                {
                    string safeClientName = string.IsNullOrWhiteSpace(trimmedClientName)
                        ? "Pet Owner" : trimmedClientName;
                    string safePetName = string.IsNullOrWhiteSpace(appt.PetName)
                        ? "your pet" : appt.PetName.Trim();
                    string safeService = string.IsNullOrWhiteSpace(appt.Service)
                        ? "Veterinary Service" : appt.Service.Trim();

                    try
                    {
                        switch (canonicalStatus)
                        {
                            case "CONFIRMED":
                                await _emailService.SendBookingConfirmedEmailAsync(
                                    targetEmail.Trim(), safeClientName, safePetName, safeService,
                                    appt.AppointmentDate,
                                    address: resolvedAddress,
                                    remarks: requestReason);
                                emailSent = true;
                                emailMessage = $"Confirmation email sent to {targetEmail.Trim()}.";
                                break;

                            case "REJECTED":
                                await _emailService.SendBookingRejectedEmailAsync(
                                    targetEmail.Trim(), safeClientName, safePetName, safeService,
                                    appt.AppointmentDate,
                                    address: resolvedAddress,
                                    remarks: requestReason);
                                emailSent = true;
                                emailMessage = $"Rejection email sent to {targetEmail.Trim()}.";
                                break;

                            case "COMPLETED":
                                await _emailService.SendBookingCompletedEmailAsync(
                                    targetEmail.Trim(), safeClientName, safePetName, safeService,
                                    appt.AppointmentDate,
                                    address: resolvedAddress,
                                    remarks: requestReason);
                                emailSent = true;
                                emailMessage = $"Completion email sent to {targetEmail.Trim()}.";
                                break;
                        }
                    }
                    catch (Exception ex)
                    {
                        emailMessage = $"Status updated to {appt.Status}, but email failed: {ex.GetBaseException().Message}";
                    }
                }
                else
                {
                    emailMessage = $"Status updated to {appt.Status}, but no client email address was found.";
                }
            }

            return Ok(new
            {
                success = true,
                id = appt.Id,
                clientName = appt.ClientName,
                clientEmail = appt.ClientEmail,
                petName = appt.PetName,
                service = appt.Service,
                appointmentDate = FormatAppointmentDateUtc(appt.AppointmentDate),
                status = appt.Status,
                reason = appt.Reason,
                emailSent,
                message = string.IsNullOrWhiteSpace(emailMessage)
                    ? $"Appointment status updated to {appt.Status}."
                    : emailMessage
            });
        }

        [HttpPost]
        public async Task<IActionResult> ArchiveAppointment([FromBody] ArchiveAppointmentRequest req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Id))
                return BadRequest(new { success = false, message = "Appointment ID is required." });

            var appt = await _context.Appointments.FirstOrDefaultAsync(a => a.Id.ToString() == req.Id);
            if (appt != null)
            {
                var archivedProp = appt.GetType().GetProperty("IsArchived", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                if (archivedProp != null && archivedProp.CanWrite && archivedProp.PropertyType == typeof(bool))
                {
                    archivedProp.SetValue(appt, true);
                    await _context.SaveChangesAsync();
                }
            }

            await WriteActivityLogAsync(
                action: "Archived Appointment",
                target: $"#APT-{req.Id}",
                details: !string.IsNullOrWhiteSpace(req.PetName) ? $"{req.PetName} ({req.ClientName})" : null
            );

            return Ok(new { success = true, id = req.Id });
        }

        [HttpPost]
        public async Task<IActionResult> RestoreAppointment([FromBody] ArchiveAppointmentRequest req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Id))
                return BadRequest(new { success = false, message = "Appointment ID is required." });

            var appt = await _context.Appointments.FirstOrDefaultAsync(a => a.Id.ToString() == req.Id);
            if (appt != null)
            {
                var archivedProp = appt.GetType().GetProperty("IsArchived", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                if (archivedProp != null && archivedProp.CanWrite && archivedProp.PropertyType == typeof(bool))
                {
                    archivedProp.SetValue(appt, false);
                    await _context.SaveChangesAsync();
                }
            }

            await WriteActivityLogAsync(
                action: "Restored Appointment",
                target: $"#APT-{req.Id}",
                details: !string.IsNullOrWhiteSpace(req.PetName) ? $"{req.PetName} ({req.ClientName})" : null
            );

            return Ok(new { success = true, id = req.Id });
        }

        [HttpPost]
        public async Task<IActionResult> DeleteAppointmentPermanently([FromBody] ArchiveAppointmentRequest req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Id))
                return BadRequest(new { success = false, message = "Appointment ID is required." });

            var appt = await _context.Appointments.FirstOrDefaultAsync(a => a.Id.ToString() == req.Id);
            if (appt != null)
            {
                _context.Appointments.Remove(appt);
                await _context.SaveChangesAsync();
            }

            await WriteActivityLogAsync(
                action: "Deleted Archived Appointment",
                target: $"#APT-{req.Id}"
            );

            return Ok(new { success = true, id = req.Id });
        }

        private static DateTime ConvertAppointmentDateToUtc(DateTime appointmentDate)
        {
            if (appointmentDate.Kind == DateTimeKind.Utc)
                return appointmentDate;

            if (appointmentDate.Kind == DateTimeKind.Local)
                return appointmentDate.ToUniversalTime();

            // Browser datetime-local values have no timezone suffix. The clinic
            // operates in the Philippines, while Render servers run in UTC.
            // Interpret these values as Asia/Manila time before saving as UTC.
            TimeZoneInfo clinicTimeZone;
            try
            {
                clinicTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila");
            }
            catch (TimeZoneNotFoundException)
            {
                clinicTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Singapore Standard Time");
            }

            return TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(appointmentDate, DateTimeKind.Unspecified),
                clinicTimeZone);
        }

        private static string FormatAppointmentDateUtc(DateTime appointmentDate)
        {
            return DateTime.SpecifyKind(appointmentDate, DateTimeKind.Utc).ToString("o");
        }

        private static bool IsTerminalAppointmentStatus(string? status)
        {
            string value = (status ?? string.Empty).Trim().ToUpperInvariant();
            return value is "CANCELLED" or "CANCELED" or "REJECTED" or "COMPLETED";
        }

        private static string? GetOptionalStringProperty(object? target, string propertyName)
        {
            if (target == null) return null;
            PropertyInfo? prop = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop == null || prop.PropertyType != typeof(string)) return null;
            string? val = prop.GetValue(target) as string;
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        }

        private static void SetOptionalStringProperty(object? target, string propertyName, string? value)
        {
            if (target == null || string.IsNullOrWhiteSpace(value)) return;
            PropertyInfo? prop = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop != null && prop.CanWrite && prop.PropertyType == typeof(string))
            {
                prop.SetValue(target, value.Trim());
            }
        }

        private static void CopyOptionalStringProperty(object source, object destination, string propertyName)
        {
            string? incoming = GetOptionalStringProperty(source, propertyName);
            if (incoming == null) return;
            PropertyInfo? destProp = destination.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (destProp != null && destProp.CanWrite && destProp.PropertyType == typeof(string))
            {
                destProp.SetValue(destination, incoming);
            }
        }

        private void RegisterAdminSessionPresence(string? fallbackName = null, string? fallbackEmail = null)
        {
            string sessionEmail = HttpContext.Session.GetString("UserEmail") ?? string.Empty;
            string sessionName = HttpContext.Session.GetString("UserName") ?? string.Empty;
            string sessionRole = HttpContext.Session.GetString("UserRole") ?? string.Empty;
            string claimEmail = User?.FindFirst(ClaimTypes.Email)?.Value ?? string.Empty;
            string claimName = User?.FindFirst(ClaimTypes.Name)?.Value ?? string.Empty;
            string claimRole = User?.FindFirst(ClaimTypes.Role)?.Value ?? string.Empty;

            string email = !string.IsNullOrWhiteSpace(sessionEmail) ? sessionEmail.Trim()
                : (!string.IsNullOrWhiteSpace(claimEmail) ? claimEmail.Trim() : (fallbackEmail ?? string.Empty).Trim());

            string name = !string.IsNullOrWhiteSpace(sessionName) ? sessionName.Trim()
                : (!string.IsNullOrWhiteSpace(claimName) ? claimName.Trim() : (fallbackName ?? string.Empty).Trim());

            string role = !string.IsNullOrWhiteSpace(sessionRole) ? sessionRole.Trim()
                : (!string.IsNullOrWhiteSpace(claimRole) ? claimRole.Trim() : "SuperAdmin");

            if (string.IsNullOrWhiteSpace(name))
            {
                name = !string.IsNullOrWhiteSpace(email) ? email.Split('@')[0] : "Clinic Admin";
            }

            if (!string.IsNullOrEmpty(name))
            {
                name = char.ToUpper(name[0]) + name.Substring(1);
            }

            string key = !string.IsNullOrWhiteSpace(email) ? email.ToLowerInvariant() : HttpContext.Session.Id;

            _activeAdmins[key] = new ActiveAdminInfo
            {
                Key = key,
                Name = name,
                Email = email,
                Role = role,
                LastSeenUtc = DateTime.UtcNow
            };
        }

        private bool IsSuperAdmin()
        {
            var role = HttpContext.Session.GetString("UserRole")
                       ?? User?.FindFirst(ClaimTypes.Role)?.Value
                       ?? string.Empty;
            return role.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase)
                   || role.Equals("Super Admin", StringComparison.OrdinalIgnoreCase);
        }

        private async Task WriteActivityLogAsync(
            string action,
            string target,
            string? overrideName = null,
            string? overrideEmail = null,
            string? overrideRole = null,
            string? details = null)
        {
            var email = !string.IsNullOrWhiteSpace(overrideEmail)
                ? overrideEmail.Trim().ToLowerInvariant()
                : (HttpContext.Session.GetString("UserEmail")
                   ?? User?.FindFirst(ClaimTypes.Email)?.Value
                   ?? "michaelradovan66@admin.com").Trim().ToLowerInvariant();

            var position = !string.IsNullOrWhiteSpace(overrideRole)
                ? overrideRole.Trim()
                : (HttpContext.Session.GetString("UserRole")
                   ?? User?.FindFirst(ClaimTypes.Role)?.Value
                   ?? "SuperAdmin").Trim();

            var name = !string.IsNullOrWhiteSpace(overrideName)
                ? overrideName.Trim()
                : (HttpContext.Session.GetString("UserName")
                   ?? User?.FindFirst(ClaimTypes.Name)?.Value
                   ?? email.Split('@')[0]).Trim();

            var user = await _context.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Email.ToLower() == email);

            if (string.IsNullOrWhiteSpace(overrideName) && !string.IsNullOrWhiteSpace(user?.FullName))
            {
                name = user.FullName.Trim();
            }

            if (!string.IsNullOrEmpty(name))
            {
                name = char.ToUpper(name[0]) + name.Substring(1);
            }

            var entry = new EmployeeActivityLog
            {
                EmployeeName = string.IsNullOrWhiteSpace(name) ? "Clinic Admin" : name,
                EmployeeEmail = string.IsNullOrWhiteSpace(email) ? "unknown@admin.com" : email,
                Position = string.IsNullOrWhiteSpace(position) ? "Editor" : position,
                Action = action.Trim(),
                Target = (target ?? string.Empty).Trim(),
                Details = string.IsNullOrWhiteSpace(details) ? null : details.Trim(),
                CreatedAtUtc = DateTime.UtcNow
            };

            _context.EmployeeActivityLogs.Add(entry);
            await _context.SaveChangesAsync();
        }

        [HttpPost]
        public async Task<IActionResult> SetEmployeeRole([FromBody] EmployeeRoleRequest req)
        {
            if (!IsSuperAdmin())
                return StatusCode(403, new { success = false, message = "Only Super Admin can manage employee access." });

            if (req == null || string.IsNullOrWhiteSpace(req.Email))
                return BadRequest(new { success = false, message = "Employee email is required." });

            var user = await _context.Users
                .FirstOrDefaultAsync(u => u.Email.ToLower() == req.Email.Trim().ToLower());

            if (user == null)
                return NotFound(new { success = false, message = "Employee account not found." });

            user.Role = req.HasDashboardAccess
                ? (req.Role.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase) ? "SuperAdmin" : "Editor")
                : "Client";

            await _context.SaveChangesAsync();

            await WriteActivityLogAsync(
                action: req.HasDashboardAccess ? "Enabled Account Access" : "Disabled Account Access",
                target: $"{user.FullName} ({user.Email})",
                details: $"Role: {user.Role}"
            );

            return Ok(new { success = true, email = user.Email, role = user.Role });
        }

        [HttpPost]
        public async Task<IActionResult> CreateEmployeeAccount([FromBody] CreateEmployeeRequest req)
        {
            if (!IsSuperAdmin())
                return StatusCode(403, new { success = false, message = "Only Super Admin can create employee accounts." });

            if (req == null || string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Password))
                return Json(new { success = false, message = "Email and password are required." });

            var email = req.Email.Trim().ToLowerInvariant();
            if (!email.EndsWith("@admin.com"))
                return Json(new { success = false, message = "Email must end with @admin.com." });

            var exists = await _context.Users.AnyAsync(u => u.Email.ToLower() == email);
            if (exists)
                return Json(new { success = false, message = "An account with this email already exists." });

            var role = req.HasDashboardAccess
                ? (string.Equals(req.Role, "SuperAdmin", StringComparison.OrdinalIgnoreCase) ? "SuperAdmin" : "Editor")
                : "Client";

            var newUser = new User
            {
                FullName = string.IsNullOrWhiteSpace(req.FullName) ? email.Split('@')[0] : req.FullName.Trim(),
                Email = email,
                Password = req.Password,
                Role = role
            };

            _context.Users.Add(newUser);
            await _context.SaveChangesAsync();

            await WriteActivityLogAsync(
                action: $"Created {role} account",
                target: $"{newUser.FullName} ({email})",
                details: $"Role: {role}"
            );

            return Json(new { success = true, message = "Account created.", role });
        }

        [HttpPost]
        public async Task<IActionResult> DeleteEmployeeAccount([FromBody] DeleteEmployeeRequest req)
        {
            if (!IsSuperAdmin())
                return StatusCode(403, new { success = false, message = "Only Super Admin can delete employee accounts." });

            if (req == null || string.IsNullOrWhiteSpace(req.Email))
                return BadRequest(new { success = false, message = "Email is required." });

            var email = req.Email.Trim().ToLowerInvariant();
            if (email == "michaelradovan66@admin.com")
                return BadRequest(new { success = false, message = "Cannot delete primary Super Admin." });

            var user = await _context.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == email);
            if (user != null)
            {
                _context.Users.Remove(user);
                await _context.SaveChangesAsync();
            }

            await WriteActivityLogAsync(
                action: "Deleted Employee Account",
                target: email
            );

            return Ok(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> LogEmployeeActivity([FromBody] EmployeeActivityLogRequest? req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Action))
                return BadRequest(new { success = false, message = "Action is required." });

            await WriteActivityLogAsync(
                action: req.Action,
                target: req.Target ?? string.Empty,
                overrideName: req.ActorName,
                overrideEmail: req.ActorEmail,
                overrideRole: req.Role,
                details: req.Details
            );

            return Ok(new { success = true });
        }

        [HttpGet]
        public async Task<IActionResult> GetActivityLogs(string? employee = null, string? date = null, int take = 50)
        {
            var query = _context.EmployeeActivityLogs.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(employee) && !employee.Equals("ALL", StringComparison.OrdinalIgnoreCase))
            {
                var empFilter = employee.Trim().ToLower();
                query = query.Where(x =>
                    x.EmployeeName.ToLower() == empFilter ||
                    x.EmployeeEmail.ToLower() == empFilter);
            }

            if (!string.IsNullOrWhiteSpace(date) && DateTime.TryParse(date, out var parsedDate))
            {
                var dayStart = DateTime.SpecifyKind(parsedDate.Date, DateTimeKind.Utc);
                var dayEnd = dayStart.AddDays(1);
                query = query.Where(x => x.CreatedAtUtc >= dayStart && x.CreatedAtUtc < dayEnd);
            }

            var logs = await query
                .OrderByDescending(x => x.CreatedAtUtc)
                .Take(Math.Clamp(take, 1, 200))
                .ToListAsync();

            return Json(logs);
        }

        [HttpPost]
        public async Task<IActionResult> UpdateHealthRecord([FromBody] PetHealthRecord model)
        {
            try
            {
                if (model == null || string.IsNullOrEmpty(model.PetName))
                {
                    return Json(new { success = false, message = "Pet Name is required." });
                }

                var existing = await _context.PetHealthRecords
                    .FirstOrDefaultAsync(r =>
                        r.PetName.ToLower() == model.PetName.ToLower() &&
                        (string.IsNullOrEmpty(model.OwnerName) || r.OwnerName.ToLower() == model.OwnerName.ToLower()));

                if (existing != null)
                {
                    existing.HealthStatus = string.IsNullOrWhiteSpace(model.HealthStatus) ? existing.HealthStatus : model.HealthStatus;
                    existing.Diagnosis = model.Diagnosis ?? existing.Diagnosis;
                    existing.VaccinesGiven = model.VaccinesGiven ?? existing.VaccinesGiven;
                    existing.WeightKg = model.WeightKg;
                    existing.TreatmentNotes = model.TreatmentNotes ?? existing.TreatmentNotes;
                    existing.NextAppointmentDate = model.NextAppointmentDate ?? existing.NextAppointmentDate;
                    existing.NextAppointmentNotes = model.NextAppointmentNotes ?? existing.NextAppointmentNotes;
                    CopyOptionalStringProperty(model, existing, "Address");
                    existing.LastUpdated = DateTime.UtcNow;
                }
                else
                {
                    model.HealthStatus = string.IsNullOrWhiteSpace(model.HealthStatus) ? "Healthy" : model.HealthStatus;
                    model.LastUpdated = DateTime.UtcNow;
                    _context.PetHealthRecords.Add(model);
                }

                await _context.SaveChangesAsync();

                await WriteActivityLogAsync(
                    action: "Updated Pet Health",
                    target: model.PetName.Trim(),
                    details: $"Status: {model.HealthStatus}"
                );

                return Json(new { success = true, message = "Pet health record saved successfully!" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }
    }
}