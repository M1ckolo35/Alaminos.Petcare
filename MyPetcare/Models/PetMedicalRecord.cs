using System.ComponentModel.DataAnnotations;

namespace MyPetcare.Models
{
    public class PetHealthRecord
    {
        [Key]
        public int Id { get; set; }

        [Required(ErrorMessage = "Pet name is required.")]
        [StringLength(100)]
        public string PetName { get; set; } = string.Empty;

        [StringLength(120)]
        public string SpeciesBreed { get; set; } = string.Empty;

        [Required(ErrorMessage = "Owner name is required.")]
        [StringLength(120)]
        public string OwnerName { get; set; } = string.Empty;

        [Required]
        [StringLength(40)]
        public string HealthStatus { get; set; } = "Healthy"; // "Healthy" or "Not Healthy"

        public bool IsHealthy => !HealthStatus.Equals("Not Healthy", StringComparison.OrdinalIgnoreCase);

        [StringLength(500)]
        public string Diagnosis { get; set; } = string.Empty;

        [StringLength(500)]
        public string VaccinesGiven { get; set; } = string.Empty;

        [Range(0, 500, ErrorMessage = "Weight must be between 0 and 500 kg.")]
        public decimal WeightKg { get; set; }

        [StringLength(1000)]
        public string TreatmentNotes { get; set; } = string.Empty;

        public DateTime? NextAppointmentDate { get; set; }

        [StringLength(250)]
        public string NextAppointmentNotes { get; set; } = string.Empty;

        public DateTime LastUpdated { get; set; } = DateTime.Now;

        [StringLength(120)]
        public string VeterinarianName { get; set; } = "Dr. Admin";
    }
}