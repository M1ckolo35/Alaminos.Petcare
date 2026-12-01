using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyPetcare.Data;
using MyPetcare.Models;
using MyPetcare.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace MyPetcare.Controllers
{
    public class HomeController : Controller
    {
        private const int SlotGapMinutes = 60;
        private static readonly TimeSpan AdminOnlineWindow = TimeSpan.FromSeconds(45);

        private static readonly ConcurrentDictionary<string, OnlineAdminEntry> _onlineAdmins = new();

        private static readonly PropertyInfo? _addressProp =
            typeof(AppointmentModel).GetProperty("Address", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)
            ?? typeof(AppointmentModel).GetProperty("ClientAddress", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);

        private readonly ApplicationDbContext _context;
        private readonly IEmailService _emailService;

        public HomeController(ApplicationDbContext context, IEmailService emailService)
        {
            _context = context;
            _emailService = emailService;
        }

        private static string GetAppointmentAddress(AppointmentModel appt)
        {
            if (_addressProp == null || !_addressProp.CanRead)
                return string.Empty;

            return _addressProp.GetValue(appt)?.ToString()?.Trim() ?? string.Empty;
        }

        private static void SetAppointmentAddress(AppointmentModel appt, string? address)
        {
            if (_addressProp == null || !_addressProp.CanWrite)
                return;

            _addressProp.SetValue(appt, string.IsNullOrWhiteSpace(address) ? null : address.Trim());
        }

        [HttpGet]
        public IActionResult ClientDashboard(string name = "Pet Owner")
        {
            string sessionEmail = HttpContext.Session.GetString("UserEmail") ?? string.Empty;
            string sessionName = HttpContext.Session.GetString("UserName") ?? string.Empty;

            string clientName = !string.IsNullOrWhiteSpace(name) && name != "Pet Owner"
                ? name.Trim()
                : (!string.IsNullOrWhiteSpace(sessionName) ? sessionName.Trim() : "Emelynradovan");

            ViewBag.ClientName = clientName;
            string lowerName = clientName.ToLowerInvariant();
            string resolvedEmail = !string.IsNullOrWhiteSpace(sessionEmail)
                ? sessionEmail.Trim()
                : $"{lowerName}@gmail.com";

            ViewBag.Appointments = new List<AppointmentModel>();
            ViewBag.OnlineAdmins = GetActiveOnlineAdmins();

            try
            {
                var matchedUser = _context.Users
                    .AsNoTracking()
                    .FirstOrDefault(u =>
                        (!string.IsNullOrWhiteSpace(sessionEmail) && u.Email != null && u.Email.ToLower() == sessionEmail.ToLower()) ||
                        (u.Email != null && u.Email.ToLower().Contains(lowerName)) ||
                        (u.FullName != null && u.FullName.ToLower() == lowerName));

                if (!string.IsNullOrWhiteSpace(matchedUser?.Email))
                {
                    resolvedEmail = matchedUser.Email.Trim();
                }

                ViewBag.UserEmail = resolvedEmail;

                ViewBag.Appointments = _context.Appointments
                    .AsNoTracking()
                    .Where(a =>
                        (a.ClientName != null && a.ClientName.ToLower() == lowerName) ||
                        (!string.IsNullOrWhiteSpace(matchedUser != null ? matchedUser.FullName : null) &&
                         a.ClientName != null && a.ClientName.ToLower() == matchedUser!.FullName!.ToLower()))
                    .OrderByDescending(a => a.Id)
                    .ToList();
            }
            catch (Exception ex)
            {
                Console.WriteLine("ClientDashboard DB error: " + ex);
                ViewBag.UserEmail = resolvedEmail;
            }

            return View("~/Views/ClientDashboard/ClientDashboard.cshtml");
        }

        [HttpGet]
        public IActionResult AdminDashboard()
        {
            ViewBag.Appointments = new List<AppointmentModel>();
            ViewBag.OnlineAdmins = GetActiveOnlineAdmins();
            var usersList = new List<User>();

            try
            {
                RegisterCurrentAdminSessionIfApplicable();

                ViewBag.Appointments = _context.Appointments
                    .AsNoTracking()
                    .OrderByDescending(a => a.Id)
                    .ToList();

                ViewBag.OnlineAdmins = GetActiveOnlineAdmins();

                usersList = _context.Users
                    .AsNoTracking()
                    .ToList();
            }
            catch (Exception ex)
            {
                Console.WriteLine("AdminDashboard DB error: " + ex);
            }

            return View("~/Views/Admin/Dashboard.cshtml", usersList);
        }

        [HttpGet]
        public IActionResult Health() => Ok("ok");

        // REAL-TIME ONLINE ADMINS: Admin calls this periodically while on dashboard
        [HttpPost]
        public IActionResult AdminHeartbeat([FromBody] AdminPresenceRequest? model)
        {
            string role = HttpContext.Session.GetString("UserRole") ?? string.Empty;
            string email = HttpContext.Session.GetString("UserEmail") ?? model?.Email ?? string.Empty;
            string name = HttpContext.Session.GetString("UserName") ?? model?.Name ?? string.Empty;

            bool isAdminRole = role.Contains("Admin", StringComparison.OrdinalIgnoreCase) ||
                               role.Equals("Editor", StringComparison.OrdinalIgnoreCase) ||
                               email.EndsWith("@admin.com", StringComparison.OrdinalIgnoreCase);

            if (!isAdminRole && string.IsNullOrWhiteSpace(email))
            {
                return Json(new { success = false, onlineAdmins = GetActiveOnlineAdmins() });
            }

            string key = !string.IsNullOrWhiteSpace(email)
                ? email.Trim().ToLowerInvariant()
                : HttpContext.Session.Id;

            string displayName = !string.IsNullOrWhiteSpace(name)
                ? name.Trim()
                : (!string.IsNullOrWhiteSpace(email) ? email.Split('@')[0] : "Clinic Admin");

            string displayRole = !string.IsNullOrWhiteSpace(role) ? role.Trim() : "Admin";

            _onlineAdmins[key] = new OnlineAdminEntry
            {
                Key = key,
                Name = displayName,
                Email = email.Trim(),
                Role = displayRole,
                LastSeenUtc = DateTime.UtcNow
            };

            return Json(new
            {
                success = true,
                onlineAdmins = GetActiveOnlineAdmins()
            });
        }

        // REAL-TIME ONLINE ADMINS: Client polls this to see who is online
        [HttpGet]
        public IActionResult GetOnlineAdmins()
        {
            var admins = GetActiveOnlineAdmins();
            return Json(new
            {
                success = true,
                count = admins.Count,
                onlineAdmins = admins
            });
        }

        // MULTI-APPOINTMENT + ADDRESS SUBMISSION
        [HttpPost]
        public IActionResult CreateMultiAppointment([FromBody] MultiAppointmentRequest? model)
        {
            if (model == null || model.Appointments == null || model.Appointments.Count == 0)
            {
                return Json(new { success = false, message = "Please add at least one appointment." });
            }

            string sessionName = HttpContext.Session.GetString("UserName") ?? string.Empty;
            string clientName = !string.IsNullOrWhiteSpace(model.ClientName)
                ? model.ClientName.Trim()
                : (!string.IsNullOrWhiteSpace(sessionName) ? sessionName.Trim() : "Pet Owner");

            string address = (model.Address ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(address))
            {
                return Json(new { success = false, message = "Please enter your complete address." });
            }

            var createdList = new List<AppointmentModel>();

            try
            {
                var pendingBatch = new List<AppointmentModel>();

                foreach (var item in model.Appointments)
                {
                    if (string.IsNullOrWhiteSpace(item.PetName) || string.IsNullOrWhiteSpace(item.Service))
                    {
                        return Json(new { success = false, message = "Each appointment requires both a pet name and a service." });
                    }

                    if (item.AppointmentDate == default)
                    {
                        return Json(new { success = false, message = $"Please select a valid date and time for {item.PetName}." });
                    }

                    DateTime targetUtc = ToUtcSafe(item.AppointmentDate);

                    if (HasSlotConflict(targetUtc, excludeId: null, out AppointmentModel? conflictAppt))
                    {
                        DateTime nextAvailable = conflictAppt!.AppointmentDate.AddMinutes(SlotGapMinutes);
                        return Json(new
                        {
                            success = false,
                            message = $"Time slot conflict for {item.PetName}: reserved by {conflictAppt.ClientName} ({conflictAppt.PetName}) at {conflictAppt.AppointmentDate:hh:mm tt}. Next available slot is {nextAvailable:hh:mm tt}."
                        });
                    }

                    if (pendingBatch.Any(p => Math.Abs((p.AppointmentDate - targetUtc).TotalMinutes) < SlotGapMinutes))
                    {
                        return Json(new
                        {
                            success = false,
                            message = $"Duplicate or overlapping time slot inside your multi-appointment batch for {item.PetName} ({targetUtc:MMM dd, yyyy hh:mm tt})."
                        });
                    }

                    var apptEntity = new AppointmentModel
                    {
                        ClientName = clientName,
                        PetName = item.PetName.Trim(),
                        Service = item.Service.Trim(),
                        AppointmentDate = targetUtc,
                        Status = "PENDING"
                    };

                    SetAppointmentAddress(apptEntity, address);
                    pendingBatch.Add(apptEntity);
                }

                _context.Appointments.AddRange(pendingBatch);
                _context.SaveChanges();
                createdList = pendingBatch;
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.ToString());
                return Json(new
                {
                    success = false,
                    message = "Could not save appointments: " + ex.GetBaseException().Message
                });
            }

            return Json(new
            {
                success = true,
                message = $"{createdList.Count} appointment(s) successfully recorded!",
                appointments = createdList.Select(a => new
                {
                    id = a.Id,
                    clientName = a.ClientName,
                    address = GetAppointmentAddress(a),
                    petName = a.PetName,
                    service = a.Service,
                    dateFormatted = a.AppointmentDate.ToString("MMM dd, yyyy - hh:mm tt"),
                    status = a.Status
                })
            });
        }

        // SINGLE APPOINTMENT (Kept for backward compatibility)
        [HttpPost]
        public IActionResult CreateAppointment([FromBody] AppointmentModel model)
        {
            if (model == null || string.IsNullOrWhiteSpace(model.PetName) || string.IsNullOrWhiteSpace(model.Service))
            {
                return Json(new { success = false, message = "Please fill in all required fields." });
            }

            if (model.AppointmentDate == default)
            {
                return Json(new { success = false, message = "Please select a valid appointment date and time." });
            }

            if (string.IsNullOrWhiteSpace(model.ClientName))
            {
                string sessionName = HttpContext.Session.GetString("UserName") ?? string.Empty;
                model.ClientName = !string.IsNullOrWhiteSpace(sessionName) ? sessionName.Trim() : "Pet Owner";
            }

            string currentAddress = GetAppointmentAddress(model);
            SetAppointmentAddress(model, currentAddress);
            model.Status = "PENDING";
            DateTime targetUtc = ToUtcSafe(model.AppointmentDate);
            model.AppointmentDate = targetUtc;

            try
            {
                if (HasSlotConflict(targetUtc, excludeId: null, out AppointmentModel? conflictAppt))
                {
                    DateTime nextAvailable = conflictAppt!.AppointmentDate.AddMinutes(SlotGapMinutes);
                    return Json(new
                    {
                        success = false,
                        message = $"Time slot conflict: reserved by {conflictAppt.ClientName} ({conflictAppt.PetName}) at {conflictAppt.AppointmentDate:hh:mm tt}. Next available slot is {nextAvailable:hh:mm tt}."
                    });
                }

                _context.Appointments.Add(model);
                _context.SaveChanges();
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.ToString());
                return Json(new
                {
                    success = false,
                    message = "Could not save appointment: " + ex.GetBaseException().Message
                });
            }

            return Json(new
            {
                success = true,
                message = "Appointment successfully recorded!",
                appointment = new
                {
                    id = model.Id,
                    clientName = model.ClientName,
                    address = GetAppointmentAddress(model),
                    petName = model.PetName,
                    service = model.Service,
                    dateFormatted = model.AppointmentDate.ToString("MMM dd, yyyy - hh:mm tt"),
                    status = model.Status
                }
            });
        }

        [HttpPost]
        public IActionResult RescheduleAppointment([FromBody] RescheduleAppointmentModel model)
        {
            if (model == null || model.Id <= 0 || model.AppointmentDate == default)
            {
                return Json(new { success = false, message = "Invalid appointment ID or schedule date." });
            }

            var appointment = _context.Appointments.FirstOrDefault(a => a.Id == model.Id);
            if (appointment == null)
            {
                return Json(new { success = false, message = $"Appointment with ID {model.Id} was not found." });
            }

            DateTime newUtc = ToUtcSafe(model.AppointmentDate);

            try
            {
                if (HasSlotConflict(newUtc, excludeId: model.Id, out AppointmentModel? conflictAppt))
                {
                    DateTime nextAvailable = conflictAppt!.AppointmentDate.AddMinutes(SlotGapMinutes);
                    return Json(new
                    {
                        success = false,
                        message = $"Cannot reschedule: conflicts with {conflictAppt.ClientName} at {conflictAppt.AppointmentDate:hh:mm tt}. Next available slot is {nextAvailable:hh:mm tt}."
                    });
                }

                appointment.AppointmentDate = newUtc;
                appointment.Status = "RESCHEDULED";
                _context.SaveChanges();

                return Json(new
                {
                    success = true,
                    message = "Appointment rescheduled successfully.",
                    id = appointment.Id,
                    status = appointment.Status,
                    dateFormatted = appointment.AppointmentDate.ToString("MMM dd, yyyy - hh:mm tt")
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.ToString());
                return Json(new { success = false, message = "Could not reschedule appointment: " + ex.GetBaseException().Message });
            }
        }

        [HttpPost]
        public IActionResult CancelAppointment([FromBody] CancelAppointmentModel model)
        {
            if (model == null || model.Id <= 0)
            {
                return Json(new { success = false, message = "Invalid appointment ID." });
            }

            var appointment = _context.Appointments.FirstOrDefault(a => a.Id == model.Id);
            if (appointment == null)
            {
                return Json(new { success = false, message = $"Appointment with ID {model.Id} was not found." });
            }

            try
            {
                appointment.Status = "CANCELLED";
                _context.SaveChanges();

                return Json(new
                {
                    success = true,
                    message = "Appointment cancelled successfully.",
                    id = appointment.Id,
                    status = appointment.Status,
                    reason = model.Reason ?? string.Empty
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.ToString());
                return Json(new { success = false, message = "Could not cancel appointment: " + ex.GetBaseException().Message });
            }
        }

        // ADMIN: Confirm, Reject, or Complete -> Updates DB + Sends Brevo Email + Returns Live Status for Client
        [HttpPost]
        public async Task<IActionResult> UpdateAppointmentStatus([FromBody] StatusUpdateModel model)
        {
            if (model == null || model.Id <= 0 || string.IsNullOrWhiteSpace(model.Status))
            {
                return Json(new { success = false, message = "Invalid data." });
            }

            try
            {
                var appointment = await _context.Appointments.FirstOrDefaultAsync(a => a.Id == model.Id);
                if (appointment == null)
                {
                    return Json(new { success = false, message = "Appointment not found." });
                }

                string normalizedStatus = model.Status.Trim().ToUpperInvariant();
                appointment.Status = normalizedStatus;
                await _context.SaveChangesAsync();

                string clientEmail = ResolveClientEmail(model.ClientEmail, appointment.ClientName);
                string apptAddress = GetAppointmentAddress(appointment);
                bool emailSent = false;
                string emailWarning = string.Empty;

                if (!string.IsNullOrWhiteSpace(clientEmail) && clientEmail.Contains('@'))
                {
                    try
                    {
                        switch (normalizedStatus)
                        {
                            case "CONFIRMED":
                                await _emailService.SendBookingConfirmedEmailAsync(
                                    clientEmail,
                                    appointment.ClientName ?? "Pet Owner",
                                    appointment.PetName ?? "your pet",
                                    appointment.Service ?? "Veterinary Service",
                                    appointment.AppointmentDate,
                                    apptAddress,
                                    model.Remarks);
                                emailSent = true;
                                break;

                            case "REJECTED":
                                await _emailService.SendBookingRejectedEmailAsync(
                                    clientEmail,
                                    appointment.ClientName ?? "Pet Owner",
                                    appointment.PetName ?? "your pet",
                                    appointment.Service ?? "Veterinary Service",
                                    appointment.AppointmentDate,
                                    apptAddress,
                                    model.Remarks);
                                emailSent = true;
                                break;

                            case "COMPLETED":
                                await _emailService.SendBookingCompletedEmailAsync(
                                    clientEmail,
                                    appointment.ClientName ?? "Pet Owner",
                                    appointment.PetName ?? "your pet",
                                    appointment.Service ?? "Veterinary Service",
                                    appointment.AppointmentDate,
                                    apptAddress,
                                    model.Remarks);
                                emailSent = true;
                                break;
                        }
                    }
                    catch (Exception emailEx)
                    {
                        emailWarning = " Status updated, but email failed: " + emailEx.GetBaseException().Message;
                        Console.WriteLine("Email notification error: " + emailEx);
                    }
                }

                return Json(new
                {
                    success = true,
                    id = appointment.Id,
                    clientName = appointment.ClientName,
                    address = apptAddress,
                    petName = appointment.PetName,
                    service = appointment.Service,
                    status = appointment.Status,
                    emailSent,
                    message = $"Appointment status updated to {appointment.Status}." +
                              (emailSent ? $" Email sent to {clientEmail}." : emailWarning)
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.ToString());
                return Json(new { success = false, message = "Could not update status: " + ex.GetBaseException().Message });
            }
        }

        private string ResolveClientEmail(string? explicitEmail, string? clientName)
        {
            if (!string.IsNullOrWhiteSpace(explicitEmail) && explicitEmail.Contains('@'))
            {
                return explicitEmail.Trim();
            }

            if (!string.IsNullOrWhiteSpace(clientName))
            {
                string lower = clientName.Trim().ToLowerInvariant();
                var user = _context.Users
                    .AsNoTracking()
                    .FirstOrDefault(u =>
                        (u.FullName != null && u.FullName.ToLower() == lower) ||
                        (u.Email != null && u.Email.ToLower().StartsWith(lower + "@")));

                if (!string.IsNullOrWhiteSpace(user?.Email) && !user.Email.EndsWith("@phone.mypetcare.local", StringComparison.OrdinalIgnoreCase))
                {
                    return user.Email.Trim();
                }

                if (!lower.Contains(' '))
                {
                    return $"{lower}@gmail.com";
                }
            }

            return string.Empty;
        }

        private void RegisterCurrentAdminSessionIfApplicable()
        {
            string role = HttpContext.Session.GetString("UserRole") ?? string.Empty;
            string email = HttpContext.Session.GetString("UserEmail") ?? string.Empty;
            string name = HttpContext.Session.GetString("UserName") ?? string.Empty;

            bool isAdmin = role.Contains("Admin", StringComparison.OrdinalIgnoreCase) ||
                           role.Equals("Editor", StringComparison.OrdinalIgnoreCase) ||
                           email.EndsWith("@admin.com", StringComparison.OrdinalIgnoreCase);

            if (!isAdmin && string.IsNullOrWhiteSpace(email))
                return;

            string key = !string.IsNullOrWhiteSpace(email) ? email.Trim().ToLowerInvariant() : HttpContext.Session.Id;
            string displayName = !string.IsNullOrWhiteSpace(name)
                ? name.Trim()
                : (!string.IsNullOrWhiteSpace(email) ? email.Split('@')[0] : "Clinic Admin");

            _onlineAdmins[key] = new OnlineAdminEntry
            {
                Key = key,
                Name = displayName,
                Email = email.Trim(),
                Role = string.IsNullOrWhiteSpace(role) ? "Admin" : role.Trim(),
                LastSeenUtc = DateTime.UtcNow
            };
        }

        private static List<OnlineAdminEntry> GetActiveOnlineAdmins()
        {
            DateTime cutoff = DateTime.UtcNow - AdminOnlineWindow;

            foreach (var kvp in _onlineAdmins)
            {
                if (kvp.Value.LastSeenUtc < cutoff)
                {
                    _onlineAdmins.TryRemove(kvp.Key, out _);
                }
            }

            return _onlineAdmins.Values
                .Where(a => a.LastSeenUtc >= cutoff)
                .OrderBy(a => a.Name)
                .ToList();
        }

        private static DateTime ToUtcSafe(DateTime value)
        {
            return value.Kind switch
            {
                DateTimeKind.Utc => value,
                DateTimeKind.Local => value.ToUniversalTime(),
                _ => DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime()
            };
        }

        private bool HasSlotConflict(DateTime candidateUtc, int? excludeId, out AppointmentModel? conflictingAppointment)
        {
            conflictingAppointment = null;

            DateTime windowStart = candidateUtc.AddMinutes(-SlotGapMinutes);
            DateTime windowEnd = candidateUtc.AddMinutes(SlotGapMinutes);

            var candidates = _context.Appointments
                .Where(a =>
                    (!excludeId.HasValue || a.Id != excludeId.Value) &&
                    a.AppointmentDate > windowStart &&
                    a.AppointmentDate < windowEnd)
                .OrderBy(a => a.AppointmentDate)
                .ToList();

            foreach (var appt in candidates)
            {
                string st = (appt.Status ?? "PENDING").Trim().ToUpperInvariant();
                if (st == "CANCELLED" || st == "CANCELED" || st == "REJECTED")
                {
                    continue;
                }

                if (Math.Abs((appt.AppointmentDate - candidateUtc).TotalMinutes) < SlotGapMinutes)
                {
                    conflictingAppointment = appt;
                    return true;
                }
            }

            return false;
        }
    }

    public class OnlineAdminEntry
    {
        public string Key { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Role { get; set; } = "Admin";
        public DateTime LastSeenUtc { get; set; }
    }

    public class AdminPresenceRequest
    {
        public string? Name { get; set; }
        public string? Email { get; set; }
    }

    public class MultiAppointmentRequest
    {
        public string? ClientName { get; set; }
        public string? Address { get; set; }
        public List<MultiAppointmentItemDto> Appointments { get; set; } = new();
    }

    public class MultiAppointmentItemDto
    {
        public string PetName { get; set; } = string.Empty;
        public string Service { get; set; } = string.Empty;
        public DateTime AppointmentDate { get; set; }
    }

    public class StatusUpdateModel
    {
        public int Id { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? ClientEmail { get; set; }
        public string? Remarks { get; set; }
    }

    public class RescheduleAppointmentModel
    {
        public int Id { get; set; }
        public DateTime AppointmentDate { get; set; }
    }

    public class CancelAppointmentModel
    {
        public int Id { get; set; }
        public string Reason { get; set; } = string.Empty;
    }
}