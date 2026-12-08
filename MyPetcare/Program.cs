
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using MyPetcare.Data;
using MyPetcare.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services.
builder.Services.AddControllersWithViews();
builder.Services.AddHttpContextAccessor();

// Groq AI Chatbot.
builder.Services.AddHttpClient("GroqClient", client =>
{
    client.BaseAddress = new Uri("https://api.groq.com/openai/v1/");
    client.Timeout = TimeSpan.FromSeconds(60);
});

// Register Groq chatbot service.
builder.Services.AddScoped<IGeminiChatService, GroqChatService>();

// Email service.
builder.Services.AddHttpClient<IEmailService, EmailService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});

// Response compression.
builder.Services.AddResponseCompression();

// Session support.
builder.Services.AddDistributedMemoryCache();

builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromHours(8);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
});

// Render forwarded headers.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor |
        ForwardedHeaders.XForwardedProto;

    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

// PostgreSQL connection string.
var connectionString =
    builder.Configuration["ConnectionStrings:PostgreSql"] ??
    builder.Configuration["DATABASE_URL"] ??
    builder.Configuration.GetConnectionString("DefaultConnection");

if (string.IsNullOrWhiteSpace(connectionString) ||
    connectionString.Contains("Data Source=", StringComparison.OrdinalIgnoreCase) ||
    connectionString.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException(
        "A valid PostgreSQL connection string is required in ConnectionStrings:PostgreSql, DATABASE_URL, or ConnectionStrings:DefaultConnection.");
}

// Register PostgreSQL database.
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseNpgsql(connectionString, npgsqlOptions =>
    {
        npgsqlOptions.EnableRetryOnFailure(
            maxRetryCount: 3,
            maxRetryDelay: TimeSpan.FromSeconds(5),
            errorCodesToAdd: null);
    })
);

var app = builder.Build();

// Middleware pipeline.
app.UseForwardedHeaders();
app.UseResponseCompression();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();

app.UseSession();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Account}/{action=Index}/{id?}");

app.Run();
