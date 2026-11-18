namespace StudentGigPlatform.Services;

/// <summary>"Payment" section of appsettings.json.</summary>
public class PaymentOptions
{
    public const string SectionName = "Payment";

    /// <summary>
    /// Lets users add Test Money to their own wallet instantly. Turn it off in a production deployment
    /// if test money should not exist there at all. Real money is never affected by this switch.
    /// </summary>
    public bool AllowTestMoneyTopUp { get; set; } = true;

    /// <summary>Largest single self top-up of Test Money, in Baht.</summary>
    public decimal MaxTestTopUp { get; set; } = 10_000m;
}
