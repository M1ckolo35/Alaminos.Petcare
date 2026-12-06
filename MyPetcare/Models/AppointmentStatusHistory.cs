using System;

namespace MyPetcare.Models
{
    public class AppointmentStatusHistory
    {
        public int Id { get; set; }
        public int AppointmentId { get; set; }
        public string PreviousStatus { get; set; } = string.Empty;
        public string NewStatus { get; set; } = string.Empty;
        public DateTime? PreviousAppointmentDate { get; set; }
        public DateTime? NewAppointmentDate { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string ChangedBy { get; set; } = "System";
        public DateTime ChangedAtUtc { get; set; } = DateTime.UtcNow;
    }
}
