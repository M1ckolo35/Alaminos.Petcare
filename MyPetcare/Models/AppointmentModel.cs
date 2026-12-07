
using System;

namespace MyPetcare.Models
{
    public class AppointmentModel
    {
        public int Id { get; set; }

        public string ClientName { get; set; } = string.Empty;
        public string ClientEmail { get; set; } = string.Empty;

        public string PetName { get; set; } = string.Empty;
        public string Service { get; set; } = string.Empty;

        public string Address { get; set; } = string.Empty;
        public string PetPhoto { get; set; } = string.Empty;

        public DateTime AppointmentDate { get; set; }

        // Pending, Confirmed, Rejected, Cancelled,
        // Rescheduled, Due, Completed
        public string Status { get; set; } = "Pending";

        // Cancellation, rejection, or rescheduling reason.
        public string Reason { get; set; } = string.Empty;
    }
}
