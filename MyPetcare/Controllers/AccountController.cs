using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyPetcare.Data;
using MyPetcare.Models;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MyPetcare.Controllers
{
    public class AccountController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IConfiguration _configuration;
        private static readonly HttpClient _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        private static readonly Regex PasswordPattern = new Regex(@"^(?=.*[A-Za-z])(?=.*\d)(?=.*[^A-Za-z0-9]).{8,}$", RegexOptions.Compiled);
        private static readonly ConcurrentDictionary<string, (string Code, DateTime ExpiresAt)> _otpStore = new();

        public AccountController(ApplicationDbContext context, IConfiguration configuration)
        {
            _context = context;
            _configuration = configuration;
        }

        // GET: Account/Index
        public IActionResult Index()
        {
            return View();
        }

        // GET: Account/Login (in case navigated directly)
        public IActionResult Login()
        {
            return View("Index");
        }

        private static string NormalizePhoneEmail(string phone)
        {
            var digitsOnly = Regex.Replace(phone.Trim(), @"\D", "");
            return $"{digitsOnly}@phone.mypetcare.local";
        }

        private static string ResolveLoginEmail(string? channel, string? email, string? phone)
        {
            if (string.Equals(channel, "phone", StringComparison.OrdinalIgnoreCase))
            {
                return NormalizePhoneEmail(phone ?? string.Empty);
            }
            return (email ?? string.Empty).Trim();
        }

        private static bool VerifyAndConsumeOtp(string contact, string? otp)
        {
            if (string.IsNullOrWhiteSpace(otp) || !Regex.IsMatch(otp.Trim(), @"^\d{6}$"))
            {
                return false;
            }

            string key = contact.Trim().ToLowerInvariant();
            if (!_otpStore.TryGetValue(key, out var entry))
            {
                return false;
            }

            if (entry.ExpiresAt < DateTime.UtcNow || entry.Code != otp.Trim())
            {
                return false;
            }

            _otpStore.TryRemove(key, out _);
            return true;
        }

        private async Task<(bool Ok, string Error)> SendOtpEmailAsync(string recipientEmail, string otpCode)
        {
            string apiKey = (_configuration["Brevo:ApiKey"] ?? string.Empty).Trim();
            string senderEmail = (_configuration["Brevo:SenderEmail"] ?? string.Empty).Trim();
            string senderName = (_configuration["Brevo:SenderName"] ?? "MyPetcare").Trim();

            if (string.IsNullOrWhiteSpace(apiKey) ||
                string.IsNullOrWhiteSpace(senderEmail) ||
                apiKey.Contains("your-brevo-api-key", StringComparison.OrdinalIgnoreCase) ||
                senderEmail.Contains("your-verified-sender", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Configure Brevo:ApiKey and a verified Brevo:SenderEmail in appsettings.json.");
            }

            var payload = new
            {
                sender = new { name = senderName, email = senderEmail },
                to = new[] { new { email = recipientEmail } },
                subject = "Your MyPetcare Verification OTP",
                textContent = $"Hello,\n\nYour 6-digit verification OTP is: {otpCode}\n\nThis code is valid for 5 minutes. If you did not request this, please ignore this email."
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email");
            request.Headers.Add("api-key", apiKey);
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                string responseBody = await response.Content.ReadAsStringAsync();
                return (false, $"Brevo API error ({(int)response.StatusCode}): {responseBody}");
            }

            return (true, string.Empty);
        }

        [HttpPost]
        public async Task<IActionResult> SendOtp([FromBody] SendOtpDto? model)
        {
            string targetContact = !string.IsNullOrWhiteSpace(model?.Contact)
                ? model!.Contact.Trim()
                : (model?.Email?.Trim() ?? string.Empty);

            if (model == null || string.IsNullOrWhiteSpace(targetContact))
            {
                return Json(new { success = false, message = "Please enter your email or phone number first." });
            }

            string contact = targetContact;
            string key = contact.ToLowerInvariant();
            string code = RandomNumberGenerator.GetInt32(100000, 999999).ToString();

            bool isEmailChannel = string.Equals(model.Channel, "email", StringComparison.OrdinalIgnoreCase) || contact.Contains('@');

            if (isEmailChannel)
            {
                try
                {
                    var (sent, apiError) = await SendOtpEmailAsync(contact, code);
                    if (!sent)
                    {
                        return Json(new { success = false, message = apiError });
                    }

                    _otpStore[key] = (code, DateTime.UtcNow.AddMinutes(5));
                    return Json(new
                    {
                        success = true,
                        message = $"OTP sent to {contact}. Check your inbox or Spam folder."
                    });
                }
                catch (Exception ex)
                {
                    _otpStore[key] = (code, DateTime.UtcNow.AddMinutes(5));
                    return Json(new
                    {
                        success = true,
                        message = $"Email API request failed ({ex.GetBaseException().Message}). Dev OTP generated for {contact}.",
                        devOtp = code
                    });
                }
            }

            // Phone number fallback (no SMS gateway configured yet, so devOtp is returned)
            _otpStore[key] = (code, DateTime.UtcNow.AddMinutes(5));
            return Json(new
            {
                success = true,
                message = $"OTP generated for {contact}.",
                devOtp = code
            });
        }

        [HttpPost]
        public async Task<IActionResult> Login([FromBody] LoginModel? model)
        {
            if (model == null || string.IsNullOrWhiteSpace(model.Password))
            {
                return Json(new { success = false, message = "Please enter your credentials and password." });
            }

            if (!model.AcceptedPrivacyPolicy)
            {
                return Json(new { success = false, message = "You must agree to the Privacy Policy before logging in." });
            }

            bool isPhone = string.Equals(model.Channel, "phone", StringComparison.OrdinalIgnoreCase);
            string rawInput = isPhone ? model.Phone.Trim() : model.Email.Trim();

            if (string.IsNullOrWhiteSpace(rawInput))
            {
                return Json(new
                {
                    success = false,
                    message = isPhone ? "Please enter your phone number." : "Please enter your email address."
                });
            }

            try
            {
                string lookupEmail = ResolveLoginEmail(model.Channel, model.Email, model.Phone);
                string normalizedLookup = lookupEmail.ToLowerInvariant();

                var existingUser = await _context.Users
                    .AsNoTracking()
                    .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedLookup && u.Password == model.Password);

                if (existingUser == null)
                {
                    return Json(new { success = false, message = "Invalid credentials or password." });
                }

                string roleValue = existingUser.Role ?? string.Empty;
                bool isAdmin = (!isPhone && rawInput.EndsWith("@admin.com", StringComparison.OrdinalIgnoreCase)) ||
                               roleValue.Contains("Admin", StringComparison.OrdinalIgnoreCase) ||
                               roleValue.Equals("Editor", StringComparison.OrdinalIgnoreCase);

                if (isAdmin)
                {
                    string normalizedRole = roleValue.Equals("Editor", StringComparison.OrdinalIgnoreCase)
                        ? "Editor"
                        : "SuperAdmin";

                    HttpContext.Session.SetString("UserEmail", existingUser.Email);
                    HttpContext.Session.SetString("UserRole", normalizedRole);

                    return Json(new
                    {
                        success = true,
                        role = normalizedRole,
                        redirectUrl = Url.Action("AdminDashboard", "Home") ?? "/Home/AdminDashboard"
                    });
                }
                else
                {
                    HttpContext.Session.SetString("UserEmail", existingUser.Email);
                    HttpContext.Session.SetString("UserRole", string.IsNullOrWhiteSpace(roleValue) ? "Client Account" : roleValue);

                    string displayName = !string.IsNullOrWhiteSpace(existingUser.FullName)
                        ? existingUser.FullName.Trim()
                        : (!isPhone && rawInput.Contains('@') ? rawInput.Split('@')[0] : "Client");

                    if (!string.IsNullOrEmpty(displayName))
                    {
                        displayName = char.ToUpper(displayName[0]) + displayName.Substring(1);
                    }

                    return Json(new
                    {
                        success = true,
                        role = "Client",
                        redirectUrl = Url.Action("ClientDashboard", "Home", new { name = displayName }) ?? $"/Home/ClientDashboard?name={Uri.EscapeDataString(displayName)}"
                    });
                }
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Login error: " + ex.GetBaseException().Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> Register([FromBody] RegisterApiDto? model)
        {
            if (model == null || string.IsNullOrWhiteSpace(model.Password))
            {
                return Json(new { success = false, message = "Please fill in all required fields." });
            }

            if (!model.AcceptedPrivacyPolicy)
            {
                return Json(new { success = false, message = "You must agree to the Privacy Policy before registering." });
            }

            string method = (model.Method ?? "email").Trim().ToLowerInvariant();
            bool isPhone = method == "phone";

            string rawContact = isPhone ? model.Phone.Trim() : model.Email.Trim();

            if (string.IsNullOrWhiteSpace(rawContact))
            {
                return Json(new
                {
                    success = false,
                    message = isPhone ? "Please enter your phone number." : "Please enter your email address."
                });
            }

            if (!isPhone && rawContact.EndsWith("@admin.com", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new { success = false, message = "Admin accounts cannot be registered publicly." });
            }

            if (!PasswordPattern.IsMatch(model.Password))
            {
                return Json(new
                {
                    success = false,
                    message = "Password must be at least 8 characters long and contain letters, numbers, and special characters."
                });
            }

            if (!VerifyAndConsumeOtp(rawContact, model.Otp))
            {
                return Json(new { success = false, message = "Invalid or expired 6-digit OTP. Please request a new OTP and try again." });
            }

            try
            {
                string accountEmail = isPhone ? NormalizePhoneEmail(rawContact) : rawContact.Trim();
                string normalizedEmail = accountEmail.ToLowerInvariant();

                bool exists = await _context.Users.AnyAsync(u => u.Email.ToLower() == normalizedEmail);
                if (exists)
                {
                    return Json(new
                    {
                        success = false,
                        message = isPhone ? "Phone number is already registered!" : "Email is already registered!"
                    });
                }

                string fallbackName = "Client";
                if (!isPhone && rawContact.Contains('@'))
                {
                    string rawName = rawContact.Split('@')[0];
                    if (!string.IsNullOrEmpty(rawName))
                        fallbackName = char.ToUpper(rawName[0]) + rawName.Substring(1);
                }

                var newUser = new User
                {
                    FullName = string.IsNullOrWhiteSpace(model.Name) ? fallbackName : model.Name.Trim(),
                    Email = accountEmail,
                    Password = model.Password,
                    Role = "Client Account"
                };

                _context.Users.Add(newUser);
                await _context.SaveChangesAsync();

                return Json(new { success = true, message = "Client registration successful! You can now log in." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "An error occurred: " + ex.GetBaseException().Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordDto? model)
        {
            string target = !string.IsNullOrWhiteSpace(model?.Contact)
                ? model!.Contact.Trim()
                : (model?.Email?.Trim() ?? string.Empty);

            if (model == null || string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(model.NewPassword))
            {
                return Json(new { success = false, message = "Please fill in all required fields." });
            }

            if (!PasswordPattern.IsMatch(model.NewPassword))
            {
                return Json(new { success = false, message = "Password must be at least 8 characters long and include letters, numbers, and special characters." });
            }

            try
            {
                string resolvedTarget = target.Contains('@') ? target : NormalizePhoneEmail(target);
                string normalized = resolvedTarget.ToLowerInvariant();

                var user = await _context.Users
                    .FirstOrDefaultAsync(u => u.Email.ToLower() == normalized);

                if (user == null)
                {
                    return Json(new { success = false, message = "Email address or phone number not found." });
                }

                user.Password = model.NewPassword;
                await _context.SaveChangesAsync();

                return Json(new { success = true, message = "Password updated successfully! You can now log in." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "An error occurred: " + ex.GetBaseException().Message });
            }
        }

        [HttpGet]
        public IActionResult Logout()
        {
            HttpContext.Session.Clear();
            return RedirectToAction("Index", "Account");
        }

        [HttpPost]
        public async Task<IActionResult> AddFriend([FromBody] FriendRequestModel model)
        {
            if (string.IsNullOrEmpty(model.UserEmail) || string.IsNullOrEmpty(model.FriendEmail))
                return Json(new { success = false, message = "Invalid email inputs." });

            if (model.UserEmail.ToLower() == model.FriendEmail.ToLower())
                return Json(new { success = false, message = "You cannot add yourself as a friend!" });

            var targetUser = await _context.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == model.FriendEmail.ToLower());
            if (targetUser == null)
                return Json(new { success = false, message = "Account not found." });

            var existing = await _context.Friends.FirstOrDefaultAsync(f =>
                (f.UserEmail == model.UserEmail && f.FriendEmail == model.FriendEmail) ||
                (f.UserEmail == model.FriendEmail && f.FriendEmail == model.UserEmail));

            if (existing != null)
                return Json(new { success = false, message = "Already friends or request pending." });

            _context.Friends.Add(new FriendModel { UserEmail = model.UserEmail, FriendEmail = model.FriendEmail, Status = "Accepted" });
            await _context.SaveChangesAsync();

            return Json(new { success = true, message = $"Added {targetUser.FullName ?? targetUser.Email} as a friend!" });
        }

        [HttpGet]
        public async Task<IActionResult> GetFriendsList(string userEmail)
        {
            var friendEmails = await _context.Friends
                .Where(f => f.UserEmail == userEmail || f.FriendEmail == userEmail)
                .Select(f => f.UserEmail == userEmail ? f.FriendEmail : f.UserEmail)
                .ToListAsync();

            var friends = await _context.Users
                .Where(u => friendEmails.Contains(u.Email))
                .Select(u => new
                {
                    email = u.Email,
                    name = u.FullName ?? u.Email,
                    avatarJson = u.ProfileAvatarJson
                })
                .ToListAsync();

            return Json(new { success = true, friends });
        }
    }

    public class SendOtpDto
    {
        public string Channel { get; set; } = "email";
        public string Contact { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Purpose { get; set; } = "register";
    }

    public class LoginModel
    {
        public string Channel { get; set; } = "email";
        public string Email { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public bool AcceptedPrivacyPolicy { get; set; } = true;
    }

    public class RegisterApiDto
    {
        public string Name { get; set; } = string.Empty;
        public string Method { get; set; } = "email";
        public string Email { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string Otp { get; set; } = string.Empty;
        public bool AcceptedPrivacyPolicy { get; set; } = true;
    }

    public class ForgotPasswordDto
    {
        public string Contact { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string NewPassword { get; set; } = string.Empty;
    }
}