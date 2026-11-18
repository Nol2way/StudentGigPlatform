namespace StudentGigPlatform.Services;

/// <summary>
/// Sign-up rules, bound from the "Registration" section of appsettings.json.
///
/// WHY does this exist? The platform is meant for students of one university. New accounts get no
/// credits (only an admin can grant them), so fake accounts cannot create money; these rules add a
/// second layer by making accounts themselves hard to mass-produce: one real university mailbox each.
/// </summary>
public class RegistrationOptions
{
    public const string SectionName = "Registration";

    /// <summary>
    /// Email domains allowed to register, e.g. ["university.ac.th"]. Sub-domains are accepted too.
    /// Empty = any domain (handy for local development).
    /// </summary>
    public string[] AllowedEmailDomains { get; set; } = Array.Empty<string>();

    /// <summary>
    /// When true a user must click the link sent to their mailbox before they can sign in, which
    /// proves they really own the address. Needs a real IEmailSender (SMTP) to be registered;
    /// without one Identity shows the link on screen, which proves nothing.
    /// </summary>
    public bool RequireConfirmedEmail { get; set; }
}
