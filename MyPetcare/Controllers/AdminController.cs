using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyPetcare.Data;
using MyPetcare.Models;
using MyPetcare.Services;
using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Claims;

namespace MyPetcare.Controllers
{
    public class ConfirmAppointmentRequest
    {
        public string Id { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? Remarks { get; set; }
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

            var users = await _context.Users.ToListAsync();
            return View(users);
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
        public async Task<IActionResult> UpdateAppointmentStatus([FromBody] ConfirmAppointmentRequest req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Id))
                return BadRequest(new { success = false, message = "Appointment ID is required." });

            var appt = await _context.Appointments.FirstOrDefaultAsync(a => a.Id.ToString() == req.Id);
            if (appt == null)
                return NotFound(new { success = false, message = "Appointment not found." });

            string rawStatus = string.IsNullOrWhiteSpace(req.Status) ? "CONFIRMED" : req.Status.Trim();
            string upperStatus = rawStatus.ToUpperInvariant();

            string canonicalStatus = upperStatus switch
            {
                "CONFIRM" or "CONFIRMED" => "CONFIRMED",
                "REJECT" or "REJECTED" => "REJECTED",
                "COMPLETE" or "COMPLETED" => "COMPLETED",
                "CANCEL" or "CANCELLED" or "CANCELED" => "CANCELLED",
                "RESCHEDULE" or "RESCHEDULED" => "RESCHEDULED",
                _ => upperStatus
            };

            appt.Status = canonicalStatus;
            await _context.SaveChangesAsync();

            await WriteActivityLogAsync(
                action: $"Marked {canonicalStatus}",
                target: $"#APT-{appt.Id}",
                details: string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks
            );

            bool emailSent = false;
            string emailMessage = string.Empty;

            if (canonicalStatus is "CONFIRMED" or "REJECTED" or "COMPLETED")
            {
                string trimmedClientName = (appt.ClientName ?? string.Empty).Trim();
                string? targetEmail = null;
                string? resolvedAddress = GetOptionalStringProperty(appt, "Address");

                if (trimmedClientName.Contains('@'))
                {
                    targetEmail = trimmedClientName;
                }
                else if (!string.IsNullOrWhiteSpace(trimmedClientName))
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
                    else if (!trimmedClientName.Contains(' '))
                    {
                        targetEmail = $"{trimmedClientName.ToLowerInvariant()}@gmail.com";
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
                    string safeClientName = string.IsNullOrWhiteSpace(trimmedClientName) ? "Pet Owner" : trimmedClientName;
                    string safePetName = string.IsNullOrWhiteSpace(appt.PetName) ? "your pet" : appt.PetName.Trim();
                    string safeService = string.IsNullOrWhiteSpace(appt.Service) ? "Veterinary Service" : appt.Service.Trim();

                    try
                    {
                        switch (canonicalStatus)
                        {
                            case "CONFIRMED":
                                await _emailService.SendBookingConfirmedEmailAsync(
                                    targetEmail.Trim(),
                                    safeClientName,
                                    safePetName,
                                    safeService,
                                    appt.AppointmentDate,
                                    address: resolvedAddress,
                                    remarks: req.Remarks
                                );
                                emailSent = true;
                                emailMessage = $"Confirmation email sent to {targetEmail.Trim()}.";
                                break;

                            case "REJECTED":
                                await _emailService.SendBookingRejectedEmailAsync(
                                    targetEmail.Trim(),
                                    safeClientName,
                                    safePetName,
                                    safeService,
                                    appt.AppointmentDate,
                                    address: resolvedAddress,
                                    remarks: req.Remarks
                                );
                                emailSent = true;
                                emailMessage = $"Rejection email sent to {targetEmail.Trim()}.";
                                break;

                            case "COMPLETED":
                                await _emailService.SendBookingCompletedEmailAsync(
                                    targetEmail.Trim(),
                                    safeClientName,
                                    safePetName,
                                    safeService,
                                    appt.AppointmentDate,
                                    address: resolvedAddress,
                                    remarks: req.Remarks
                                );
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
                petName = appt.PetName,
                service = appt.Service,
                status = appt.Status,
                emailSent,
                message = string.IsNullOrWhiteSpace(emailMessage)
                    ? $"Appointment status updated to {appt.Status}."
                    : emailMessage
            });
        }

        private static string? GetOptionalStringProperty(object? target, string propertyName)
        {
            if (target == null) return null;
            PropertyInfo? prop = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop == null || prop.PropertyType != typeof(string)) return null;
            string? val = prop.GetValue(target) as string;
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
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