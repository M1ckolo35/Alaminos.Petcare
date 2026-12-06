using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyPetcare.Data;
using MyPetcare.Models;
using MyPetcare.Services;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MyPetcare.Controllers
{
    public class LoginModel
    {
        public string Email { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public bool AcceptedPrivacyPolicy { get; set; }
    }

    public class SendOtpRequest
    {
        public string? Channel { get; set; }
        public string? Email { get; set; }
        public string? Contact { get; set; }
        public string? Purpose { get; set; }
    }

    public class RegisterClientRequest
    {
        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string Otp { get; set; } = string.Empty;
        public bool AcceptedPrivacyPolicy { get; set; }
    }

    public class ForgotPasswordRequest
    {
        public string Email { get; set; } = string.Empty;
        public string NewPassword { get; set; } = string.Empty;
    }

    public class AccountController : Controller
    {
        private const string SuperAdminEmail = "michaelradovan66@admin.com";
        private const string OtpCodeSessionKey = "RegisterOtpCode";
        private const string OtpEmailSessionKey = "RegisterOtpEmail";
        private const string OtpExpirySessionKey = "RegisterOtpExpiryUtc";
        private static readonly Regex StrongPasswordRegex =
            new(@"^(?=.*[A-Za-z])(?=.*\d)(?=.*[^A-Za-z0-9]).{8,}$", RegexOptions.Compiled);

        private readonly ApplicationDbContext _context;
        private readonly IEmailService? _emailService;
        private readonly IConfiguration? _configuration;

        public AccountController(
            ApplicationDbContext context,
            IEmailService? emailService = null,
            IConfiguration? configuration = null)
        {
            _context = context;
            _emailService = emailService;
            _configuration = configuration;
        }

        // GET: Account/Index
        public IActionResult Index()
        {
            return View();
        }

        // POST: Account/Login
        [HttpPost]
        public async Task<IActionResult> Login([FromBody] LoginModel model)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));

            try
            {
                if (model == null ||
                    string.IsNullOrWhiteSpace(model.Email) ||
                    string.IsNullOrWhiteSpace(model.Password))
                {
                    return Json(new
                    {
                        success = false,
                        message = "Please enter both email and password."
                    });
                }

                string email = model.Email.Trim().ToLowerInvariant();
                string password = model.Password;

                var existingUser = await _context.Users
                    .AsNoTracking()
                    .Where(u => u.Email != null &&
                                EF.Functions.ILike(u.Email, email))
                    .Select(u => new
                    {
                        u.Email,
                        u.Password,
                        u.FullName,
                        u.Role
                    })
                    .FirstOrDefaultAsync(cts.Token);

                if (existingUser == null ||
                    !string.Equals(existingUser.Password, password, StringComparison.Ordinal))
                {
                    return Json(new
                    {
                        success = false,
                        message = "Invalid email or password."
                    });
                }

                string role = !string.IsNullOrWhiteSpace(existingUser.Role)
                    ? existingUser.Role.Trim()
                    : (email.Equals(SuperAdminEmail, StringComparison.OrdinalIgnoreCase)
                        ? "SuperAdmin"
                        : (email.EndsWith("@admin.com", StringComparison.OrdinalIgnoreCase)
                            ? "Editor"
                            : "Client"));

                string resolvedEmail = existingUser.Email ?? email;
                string resolvedName = string.IsNullOrWhiteSpace(existingUser.FullName)
                    ? email.Split('@')[0]
                    : existingUser.FullName.Trim();

                HttpContext.Session.Clear();
                HttpContext.Session.SetString("UserEmail", resolvedEmail);
                HttpContext.Session.SetString("UserName", resolvedName);
                HttpContext.Session.SetString("UserRole", role);
                await HttpContext.Session.CommitAsync(cts.Token);

                bool isAdmin =
                    email.EndsWith("@admin.com", StringComparison.OrdinalIgnoreCase)
                    || role.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase)
                    || role.Equals("Super Admin", StringComparison.OrdinalIgnoreCase)
                    || role.Equals("Editor", StringComparison.OrdinalIgnoreCase);

                string redirectUrl = isAdmin
                    ? (Url.Action("Dashboard", "Admin") ?? "/Admin/Dashboard")
                    : (Url.Action("ClientDashboard", "Home") ?? "/Home/ClientDashboard");

                return Json(new
                {
                    success = true,
                    role,
                    userName = resolvedName,
                    redirectUrl
                });
            }
            catch (OperationCanceledException)
            {
                return StatusCode(504, new
                {
                    success = false,
                    message = "Login timed out while connecting to the database. Check your internet or database status."
                });
            }
            catch (Exception ex)
            {
                var baseEx = ex.GetBaseException();
                string detail = baseEx.Message.Contains("No such host is known", StringComparison.OrdinalIgnoreCase)
                    ? "Database host unreachable ('No such host is known'). Check your connection string and network."
                    : baseEx.Message;

                return StatusCode(500, new
                {
                    success = false,
                    message = detail
                });
            }
        }

        // POST: Account/SendOtp
        [HttpPost]
        public async Task<IActionResult> SendOtp([FromBody] SendOtpRequest req)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));

            try
            {
                string rawEmail = (req?.Email ?? req?.Contact ?? string.Empty)
                    .Trim()
                    .ToLowerInvariant();

                if (string.IsNullOrWhiteSpace(rawEmail) || !rawEmail.Contains('@'))
                {
                    return Json(new
                    {
                        success = false,
                        message = "Please enter a valid email address."
                    });
                }

                bool alreadyExists = await _context.Users
                    .AsNoTracking()
                    .AnyAsync(u => u.Email != null &&
                                   EF.Functions.ILike(u.Email, rawEmail), cts.Token);

                if (alreadyExists)
                {
                    return Json(new
                    {
                        success = false,
                        message = "An account with this email already exists."
                    });
                }

                string otp = RandomNumberGenerator
                    .GetInt32(100000, 1000000)
                    .ToString("D6");

                DateTime expiresUtc = DateTime.UtcNow.AddMinutes(10);

                HttpContext.Session.SetString(OtpCodeSessionKey, otp);
                HttpContext.Session.SetString(OtpEmailSessionKey, rawEmail);
                HttpContext.Session.SetString(OtpExpirySessionKey, expiresUtc.ToString("O"));
                await HttpContext.Session.CommitAsync(cts.Token);

                string apiKey = (_configuration?["Brevo:ApiKey"] ?? string.Empty).Trim();
                string senderEmail = (_configuration?["Brevo:SenderEmail"] ?? string.Empty).Trim();

                if (!string.IsNullOrWhiteSpace(apiKey) &&
                    !string.IsNullOrWhiteSpace(senderEmail) &&
                    _emailService != null)
                {
                    try
                    {
                        await _emailService.SendBookingConfirmedEmailAsync(
                            rawEmail,
                            rawEmail.Split('@')[0],
                            "Account Verification",
                            $"Your MyPetcare verification OTP is: {otp}",
                            expiresUtc.ToLocalTime(),
                            remarks: "Enter this 6-digit OTP to complete your registration. Valid for 10 minutes."
                        );

                        return Json(new
                        {
                            success = true,
                            message = $"6-digit OTP sent to {rawEmail}."
                        });
                    }
                    catch
                    {
                        return Json(new
                        {
                            success = true,
                            devOtp = otp,
                            message = $"OTP generated for {rawEmail} (email delivery fallback)."
                        });
                    }
                }

                return Json(new
                {
                    success = true,
                    devOtp = otp,
                    message = $"OTP ready for {rawEmail}."
                });
            }
            catch (OperationCanceledException)
            {
                return StatusCode(504, new
                {
                    success = false,
                    message = "OTP request timed out while checking the database."
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = ex.GetBaseException().Message
                });
            }
        }

        // POST: Account/Register
        [HttpPost]
        public async Task<IActionResult> Register([FromBody] RegisterClientRequest req)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));

            try
            {
                if (req == null ||
                    string.IsNullOrWhiteSpace(req.Name) ||
                    string.IsNullOrWhiteSpace(req.Email) ||
                    string.IsNullOrWhiteSpace(req.Password))
                {
                    return Json(new
                    {
                        success = false,
                        message = "Please complete all required registration fields."
                    });
                }

                if (!StrongPasswordRegex.IsMatch(req.Password))
                {
                    return Json(new
                    {
                        success = false,
                        message = "Password must be at least 8 characters and include a letter, number, and special character."
                    });
                }

                if (!req.AcceptedPrivacyPolicy)
                {
                    return Json(new
                    {
                        success = false,
                        message = "Please agree to the Privacy Policy first."
                    });
                }

                string normalizedEmail = req.Email.Trim().ToLowerInvariant();
                string enteredOtp = (req.Otp ?? string.Empty).Trim();

                string? savedOtp = HttpContext.Session.GetString(OtpCodeSessionKey);
                string? savedEmail = HttpContext.Session.GetString(OtpEmailSessionKey);
                string? savedExpiryStr = HttpContext.Session.GetString(OtpExpirySessionKey);

                bool validExpiry =
                    DateTime.TryParse(
                        savedExpiryStr,
                        null,
                        System.Globalization.DateTimeStyles.RoundtripKind,
                        out DateTime expiryUtc)
                    && DateTime.UtcNow <= expiryUtc;

                if (string.IsNullOrWhiteSpace(savedOtp) ||
                    !string.Equals(savedEmail, normalizedEmail, StringComparison.OrdinalIgnoreCase) ||
                    !validExpiry ||
                    !string.Equals(savedOtp, enteredOtp, StringComparison.Ordinal))
                {
                    return Json(new
                    {
                        success = false,
                        message = "Invalid or expired 6-digit OTP. Please request a new OTP."
                    });
                }

                bool exists = await _context.Users
                    .AsNoTracking()
                    .AnyAsync(u => u.Email != null &&
                                   EF.Functions.ILike(u.Email, normalizedEmail), cts.Token);

                if (exists)
                {
                    return Json(new
                    {
                        success = false,
                        message = "An account with this email is already registered."
                    });
                }

                var newUser = new User
                {
                    FullName = req.Name.Trim(),
                    Email = normalizedEmail,
                    Password = req.Password,
                    Role = normalizedEmail.EndsWith("@admin.com", StringComparison.OrdinalIgnoreCase)
                        ? "Editor"
                        : "Client"
                };

                _context.Users.Add(newUser);
                await _context.SaveChangesAsync(cts.Token);

                HttpContext.Session.Remove(OtpCodeSessionKey);
                HttpContext.Session.Remove(OtpEmailSessionKey);
                HttpContext.Session.Remove(OtpExpirySessionKey);
                await HttpContext.Session.CommitAsync(cts.Token);

                return Json(new
                {
                    success = true,
                    message = "Account created successfully! You can now log in."
                });
            }
            catch (OperationCanceledException)
            {
                return StatusCode(504, new
                {
                    success = false,
                    message = "Registration timed out while connecting to the database."
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = ex.GetBaseException().Message
                });
            }
        }

        // POST: Account/ForgotPassword
        [HttpPost]
        public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest req)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));

            try
            {
                if (req == null ||
                    string.IsNullOrWhiteSpace(req.Email) ||
                    string.IsNullOrWhiteSpace(req.NewPassword))
                {
                    return Json(new
                    {
                        success = false,
                        message = "Email and new password are required."
                    });
                }

                if (!StrongPasswordRegex.IsMatch(req.NewPassword))
                {
                    return Json(new
                    {
                        success = false,
                        message = "Password must be at least 8 characters and include a letter, number, and special character."
                    });
                }

                string normalizedEmail = req.Email.Trim().ToLowerInvariant();

                var user = await _context.Users
                    .FirstOrDefaultAsync(u =>
                        u.Email != null &&
                        EF.Functions.ILike(u.Email, normalizedEmail), cts.Token);

                if (user == null)
                {
                    return Json(new
                    {
                        success = false,
                        message = "No account found with that email address."
                    });
                }

                user.Password = req.NewPassword;
                await _context.SaveChangesAsync(cts.Token);

                return Json(new
                {
                    success = true,
                    message = "Password updated successfully."
                });
            }
            catch (OperationCanceledException)
            {
                return StatusCode(504, new
                {
                    success = false,
                    message = "Password reset timed out while connecting to the database."
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = ex.GetBaseException().Message
                });
            }
        }

        // GET: Account/Logout
        [HttpGet]
        public async Task<IActionResult> Logout()
        {
            HttpContext.Session.Clear();
            await HttpContext.Session.CommitAsync();
            return RedirectToAction("Index", "Account");
        }
    }
}