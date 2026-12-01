using System.ComponentModel.DataAnnotations;

public class EmployeeActivityLog
{
    public int Id { get; set; }

    [Required, MaxLength(120)]
    public string EmployeeName { get; set; } = string.Empty;

    [Required, EmailAddress, MaxLength(150)]
    public string EmployeeEmail { get; set; } = string.Empty;

    [Required, MaxLength(80)]
    public string Position { get; set; } = string.Empty;

    [Required, MaxLength(150)]
    public string Action { get; set; } = string.Empty;

    [Required, MaxLength(200)]
    public string Target { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? Details { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}