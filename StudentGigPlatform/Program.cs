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
// SQLite = zero-setup single-file DB. To use SQL Server: add Microsoft.EntityFrameworkCore.SqlServer,
// switch to UseSqlServer(...) and regenerate the migrations.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connectionString));

// ============================================================ 2. ASP.NET Core Identity + Roles
builder.Services
    .AddDefaultIdentity<User>(options =>
    {
        options.SignIn.RequireConfirmedAccount = false;   // no email sender configured in this project
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 8;
    })
    .AddRoles<IdentityRole>()                              // enables [Authorize(Roles = "...")]
    .AddUserManager<ApplicationUserManager>()              // auto-assigns "Student" to new users
    .AddEntityFrameworkStores<ApplicationDbContext>()      // users/roles stored via our DbContext
    .AddErrorDescriber<LocalizedIdentityErrorDescriber>(); // Identity error messages in Thai/English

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

var app = builder.Build();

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

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Gig}/{action=Index}/{id?}");
app.MapRazorPages();
app.MapHub<GigChatHub>("/hubs/chat");   // SignalR endpoint used by Views/Gig/Chat.cshtml

app.Run();
