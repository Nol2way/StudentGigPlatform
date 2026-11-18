using System.ComponentModel.DataAnnotations;
using StudentGigPlatform.Models;
using StudentGigPlatform.Services;

namespace StudentGigPlatform.ViewModels;

/// <summary>Model for Views/Payment/Wallet.cshtml.</summary>
public class WalletViewModel
{
    public decimal TestBalance { get; init; }
    public IReadOnlyList<WalletEntry> History { get; init; } = Array.Empty<WalletEntry>();

    /// <summary>False when the server has switched self top-ups off (Payment:AllowTestMoneyTopUp).</summary>
    public bool TestTopUpEnabled { get; init; }
    public decimal MaxTestTopUp { get; init; }

    public TopUpTestMoneyViewModel TopUpForm { get; init; } = new();
}

/// <summary>Form model for the Test Money self top-up. There is deliberately no currency field:
/// the action can only ever add Test Money, whatever the request contains.</summary>
public class TopUpTestMoneyViewModel
{
    // Nullable + [Required]: a POST without the field must be rejected. With a non-nullable property and
    // a default of 100, a request that simply left the field out was silently topped up by 100 Baht.
    // (The form's suggested 100 is now set by the GET action instead.)
    [Required(ErrorMessage = "The {0} field is required.")]
    // Invariant-culture limits so "0.01" parses the same way whatever the UI language is. The real upper
    // limit is Payment:MaxTestTopUp, enforced by PaymentService; this is only the form-level check.
    [Range(typeof(decimal), "0.01", "10000", ParseLimitsInInvariantCulture = true,
        ErrorMessage = "Top-up amount must be between {1} and {2} Baht.")]
    [Display(Name = "Amount (Baht)")]
    public decimal? Amount { get; set; }
}

/// <summary>Shared presentation helpers for showing a reward in the gig's own unit.</summary>
public static class CurrencyDisplay
{
    /// <summary>English resource key of the unit label (the view translates it with L[...]).</summary>
    public static string UnitKey(CurrencyType? currency) => currency switch
    {
        null => "credits",
        CurrencyType.TestMoney => "THB (test)",
        _ => string.Empty
    };

    public static string NameKey(CurrencyType currency) => currency switch
    {
        CurrencyType.TestMoney => "Test Money",
        _ => string.Empty
    };

    public static string TypeKey(WalletTransactionType type) => type switch
    {
        WalletTransactionType.TopUp => "Top-up",
        WalletTransactionType.EscrowHold => "Escrow hold",
        WalletTransactionType.EscrowRelease => "Payment received",
        WalletTransactionType.EscrowRefund => "Escrow refund",
        _ => type.ToString()
    };
}
