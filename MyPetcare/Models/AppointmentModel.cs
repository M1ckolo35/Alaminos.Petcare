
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

        public string Status { get; set; } = "Pending";

        // Stores the reason for cancellation or rescheduling.
        public string Reason { get; set; } = string.Empty;
    }
}
