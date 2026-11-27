using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyPetcare.Data;
using MyPetcare.Models;
using MyPetcare.Services;

namespace MyPetcare.Controllers
{
    public class ConfirmAppointmentRequest
    {
        public string Id { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
    }

    public class AdminController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IEmailService _emailService;

        public AdminController(ApplicationDbContext context, IEmailService emailService)
        {
            _context = context;
            _emailService = emailService;
        }

        public async Task<IActionResult> Dashboard()
        {
            var appointments = await _context.Appointments
                .OrderByDescending(a => a.AppointmentDate)
                .ToListAsync();

            ViewBag.Appointments = appointments;

            var healthRecords = await _context.PetHealthRecords.ToListAsync();
            ViewBag.HealthRecords = healthRecords;

            var users = await _context.Users.ToListAsync();

            return View(users);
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

            appt.Status = req.Status;
            await _context.SaveChangesAsync();

            if (req.Status.Equals("Confirmed", StringComparison.OrdinalIgnoreCase))
            {
                var clientUser = await _context.Users
                    .FirstOrDefaultAsync(u => u.FullName.ToLower() == appt.ClientName.ToLower());

                if (!string.IsNullOrWhiteSpace(clientUser?.Email))
                {
                    try
                    {
                        await _emailService.SendBookingConfirmedEmailAsync(
                            clientUser.Email,
                            appt.ClientName,
                            appt.PetName,
                            appt.Service,
                            appt.AppointmentDate
                        );
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("Email send failed: " + ex.Message);
                    }
                }
            }

            return Ok(new { success = true, status = appt.Status });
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
                    .FirstOrDefaultAsync(r => r.PetName.ToLower() == model.PetName.ToLower());

                if (existing != null)
                {
                    existing.Diagnosis = model.Diagnosis;
                    existing.VaccinesGiven = model.VaccinesGiven;
                    existing.WeightKg = model.WeightKg;
                    existing.TreatmentNotes = model.TreatmentNotes;
                    existing.LastUpdated = DateTime.UtcNow;
                }
                else
                {
                    model.LastUpdated = DateTime.UtcNow;
                    _context.PetHealthRecords.Add(model);
                }

                await _context.SaveChangesAsync();
                return Json(new { success = true, message = "Pet health record saved successfully!" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }
    }
}