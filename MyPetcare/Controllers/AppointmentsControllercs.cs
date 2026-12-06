using Microsoft.AspNetCore.Mvc;
using MyPetcare.Services;

namespace MyPetcare.Controllers;

public class AppointmentsController : Controller
{
    private readonly AppointmentService _appointmentService;

    public AppointmentsController(AppointmentService appointmentService)
    {
        _appointmentService = appointmentService;
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(int id, string? notes = null)
    {
        var updated = await _appointmentService.UpdateAppointmentStatusAsync(id, "Confirmed", notes);
        TempData[updated ? "Success" : "Error"] = updated
            ? "Appointment confirmed and email notification processed."
            : "Appointment not found.";

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(int id, string? notes = null)
    {
        var updated = await _appointmentService.UpdateAppointmentStatusAsync(id, "Rejected", notes);
        TempData[updated ? "Success" : "Error"] = updated
            ? "Appointment rejected and email notification processed."
            : "Appointment not found.";

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Complete(int id, string? notes = null)
    {
        var updated = await _appointmentService.UpdateAppointmentStatusAsync(id, "Completed", notes);
        TempData[updated ? "Success" : "Error"] = updated
            ? "Appointment completed and email notification processed."
            : "Appointment not found.";

        return RedirectToAction(nameof(Index));
    }
}