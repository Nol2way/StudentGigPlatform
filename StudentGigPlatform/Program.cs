using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.WebEncoders;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using StudentGigPlatform;
using StudentGigPlatform.Data;
using StudentGigPlatform.Hubs;
using StudentGigPlatform.Models;
using StudentGigPlatform.Services;

var builder = WebApplication.CreateBuilder(args);

// ============================================================ 1. EF Core (Code-First)
// The schema is generated from the entity classes via migrations (dotnet ef migrations add ...).
// MySQL through the Pomelo provider. The connection string in appsettings.json has no password: in
// Development the full string (with password) comes from user-secrets, in production from the
// ConnectionStrings__DefaultConnection environment variable. Never commit a password.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

// A fixed server version (instead of ServerVersion.AutoDetect) means no connection is needed to build the
// model, so "dotnet ef migrations add" works offline. Override with Database:ServerVersion if needed.
var serverVersion = ServerVersion.Parse(builder.Configuration["Database:ServerVersion"] ?? "8.0.40-mysql");

builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseMySql(connectionString, serverVersion,
    // Retries a WHOLE transaction on transient errors, e.g. an InnoDB deadlock between two concurrent
    // money operations. Safe here: every explicit transaction already runs inside
    // CreateExecutionStrategy().ExecuteAsync(...) and clears the change tracker before retrying.
    mysql => mysql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(2), errorNumbersToAdd: null)));

// ============================================================ 2. ASP.NET Core Identity + Roles
var registrationSection = builder.Configuration.GetSection(RegistrationOptions.SectionName);
builder.Services.Configure<RegistrationOptions>(registrationSection);
var registration = registrationSection.Get<RegistrationOptions>() ?? new RegistrationOptions();

builder.Services
    .AddDefaultIdentity<User>(options =>
    {
        // Off by default because no email sender is configured in this project; see RegistrationOptions.
        options.SignIn.RequireConfirmedAccount = registration.RequireConfirmedEmail;
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 8;
    })
    .AddRoles<IdentityRole>()                              // enables [Authorize(Roles = "...")]
    .AddUserManager<ApplicationUserManager>()              // auto-assigns "Student" to new users
    .AddUserValidator<AllowedEmailDomainValidator>()       // only university addresses may register
    .AddEntityFrameworkStores<ApplicationDbContext>()      // users/roles stored via our DbContext
    .AddErrorDescriber<LocalizedIdentityErrorDescriber>(); // Identity error messages in Thai/English

// ============================================================ 2b. OAuth 2.0 login ("Continue with Google")
// Identity's built-in /Identity/Account/ExternalLogin page does the rest: on the first Google login it
// asks for (pre-filled) email, creates the account through ApplicationUserManager (so the user gets the
// Student role and the email-domain rule still applies) and links the Google account to it.
// The button only appears when credentials are configured. Keep the secret out of git:
//   dotnet user-secrets set "Authentication:Google:ClientId" "<id>.apps.googleusercontent.com"
//   dotnet user-secrets set "Authentication:Google:ClientSecret" "<secret>"
// Authorized redirect URI in Google Cloud Console: https://localhost:7240/signin-google
var googleClientId = builder.Configuration["Authentication:Google:ClientId"];
var googleClientSecret = builder.Configuration["Authentication:Google:ClientSecret"];
if (!string.IsNullOrWhiteSpace(googleClientId) && !string.IsNullOrWhiteSpace(googleClientSecret))
{
    builder.Services.AddAuthentication().AddGoogle(options =>
    {
        options.ClientId = googleClientId;
        options.ClientSecret = googleClientSecret;
        options.CallbackPath = "/signin-google";
        // Always show Google's account chooser, so a shared lab computer doesn't silently reuse
        // whoever was last signed in to Google.
        options.Events.OnRedirectToAuthorizationEndpoint = context =>
        {
            context.Response.Redirect(context.RedirectUri + "&prompt=select_account");
            return Task.CompletedTask;
        };
    });
}

// ============================================================ 3. Localization (Thai / English)
// English text doubles as the resource key; Thai translations live in Resources/SharedResource.th.resx.
builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
// By default Razor HTML-encodes every non-ASCII character (Thai becomes "&#xE2B;..."). Allowing the
// Thai Unicode block keeps the HTML readable and smaller; < > & " are still encoded, so XSS
// protection is unchanged.
builder.Services.Configure<WebEncoderOptions>(options =>
    options.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.BasicLatin, UnicodeRanges.Latin1Supplement,
        UnicodeRanges.GeneralPunctuation, UnicodeRanges.Thai));

// ============================================================ 4. MVC + Razor Pages + SignalR
builder.Services.AddControllersWithViews()
    .AddViewLocalization()
    // Validation messages and [Display] names on ViewModels are translated via the same shared resource.
    .AddDataAnnotationsLocalization(options =>
        options.DataAnnotationLocalizerProvider = (_, factory) => factory.Create(typeof(SharedResource)));
builder.Services.AddRazorPages();   // Identity's built-in /Identity/Account/* pages are Razor Pages

// Translate validation/model-binding messages everywhere (also in Identity's own models). Needs the
// localizer factory from DI, hence Configure<IStringLocalizerFactory> instead of AddMvcOptions.
builder.Services.AddOptions<Microsoft.AspNetCore.Mvc.MvcOptions>()
    .Configure<IStringLocalizerFactory>((options, factory) =>
    {
        options.ModelMetadataDetailsProviders.Add(new LocalizedValidationMetadataProvider(factory));

        var L = factory.Create(typeof(SharedResource));
        var m = options.ModelBindingMessageProvider;
        m.SetValueMustNotBeNullAccessor(_ => L["A value is required."]);
        m.SetMissingBindRequiredValueAccessor(name => L["A value for the '{0}' parameter or property was not provided.", name]);
        m.SetMissingKeyOrValueAccessor(() => L["A value is required."]);
        m.SetMissingRequestBodyRequiredValueAccessor(() => L["A non-empty request body is required."]);
        m.SetAttemptedValueIsInvalidAccessor((value, name) => L["The value '{0}' is not valid for {1}.", value, name]);
        m.SetNonPropertyAttemptedValueIsInvalidAccessor(value => L["The value '{0}' is not valid.", value]);
        m.SetUnknownValueIsInvalidAccessor(name => L["The supplied value is invalid for {0}.", name]);
        m.SetNonPropertyUnknownValueIsInvalidAccessor(() => L["The supplied value is invalid."]);
        m.SetValueIsInvalidAccessor(value => L["The value '{0}' is invalid.", value]);
        m.SetValueMustBeANumberAccessor(name => L["The field {0} must be a number.", name]);
        m.SetNonPropertyValueMustBeANumberAccessor(() => L["The field must be a number."]);
    });
builder.Services.AddSignalR();

// ============================================================ 5. Application services (Dependency Injection)
// WHY Scoped lifetime? One instance per HTTP request (or per hub call). All services in that
// request share the SAME DbContext, which is required for them to take part in the same
// database transaction, and the context is disposed when the request ends.
builder.Services.AddScoped<IGigService, GigService>();
builder.Services.AddScoped<IGigTransactionService, GigTransactionService>();
builder.Services.AddScoped<IChatService, ChatService>();
builder.Services.AddScoped<IAdminService, AdminService>();
builder.Services.AddScoped<IAttachmentService, AttachmentService>();
builder.Services.AddScoped<IBookmarkService, BookmarkService>();
builder.Services.Configure<AttachmentOptions>(builder.Configuration.GetSection(AttachmentOptions.SectionName));
// One PaymentService instance per request, exposed under two interfaces: controllers get IPaymentService
// (balances, history, top-up); only GigTransactionService gets IMoneyEscrow (it can move escrow money).
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<IPaymentService>(sp => sp.GetRequiredService<PaymentService>());
builder.Services.AddScoped<IMoneyEscrow>(sp => sp.GetRequiredService<PaymentService>());
builder.Services.Configure<PaymentOptions>(builder.Configuration.GetSection(PaymentOptions.SectionName));
// Singleton on purpose: the used form tokens must outlive a single request.
builder.Services.AddSingleton<ISubmissionGuard, SubmissionGuard>();

// Real email (confirm account / reset password) only when an SMTP server is configured.
var smtpSection = builder.Configuration.GetSection(SmtpOptions.SectionName);
var smtp = smtpSection.Get<SmtpOptions>() ?? new SmtpOptions();
if (smtp.IsConfigured)
{
    builder.Services.Configure<SmtpOptions>(smtpSection);
    builder.Services.AddTransient<Microsoft.AspNetCore.Identity.UI.Services.IEmailSender, SmtpEmailSender>();
}

// Per-user limit on Test Money top-ups (built into ASP.NET Core 7+, no package needed).
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(StudentGigPlatform.Controllers.PaymentController.TopUpRateLimitPolicy, http =>
        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            // Partition by user id: one student's script cannot use up everyone else's quota.
            partitionKey: http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "anonymous",
            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue("Payment:TopUpsPerMinute", 10),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

var app = builder.Build();

if (registration.RequireConfirmedEmail && !smtp.IsConfigured)
    app.Logger.LogWarning("Registration:RequireConfirmedEmail is on but no Smtp:Host/FromAddress is configured: " +
                          "the confirmation link is shown on screen, so it does not prove the user owns the address.");

// ============================================================ 6. Startup: migrations + seed data
// Creates the roles (always), plus demo accounts in Development only.
await DataSeeder.SeedAsync(app.Services, seedDemoUsers: app.Environment.IsDevelopment());

// ============================================================ 7. HTTP request pipeline (order matters)
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

// Picks the request culture from (1) ?culture=th, (2) the language cookie set by the switcher,
// (3) the browser's Accept-Language header; falls back to English.
var supportedCultures = new[] { new CultureInfo("en"), new CultureInfo("th") };
app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new RequestCulture("en"),
    SupportedCultures = supportedCultures,
    SupportedUICultures = supportedCultures
});

app.UseRouting();

app.UseAuthentication();   // 1st: who are you? (reads the Identity cookie, also for SignalR)
app.UseAuthorization();    // 2nd: are you allowed? (evaluates [Authorize] / roles)
app.UseRateLimiter();      // after authentication, so limits can be partitioned per user

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Gig}/{action=Index}/{id?}");
app.MapRazorPages();
app.MapHub<GigChatHub>("/hubs/chat");   // SignalR endpoint used by Views/Gig/Chat.cshtml

app.Run();
