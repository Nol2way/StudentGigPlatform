namespace StudentGigPlatform.Models;

/// <summary>
/// The kinds of MONEY a wallet can hold, in addition to the platform credits (Gig.Currency = null).
/// The platform has only Test Money: simulated Baht for trying out the escrow flow.
///
/// Every ledger row is tagged with its currency and every SQL statement that moves money names exactly
/// one balance column, so credits and Test Money can never mix.
///
/// The numeric values are stored in the database: never renumber them. Value 1 used to be Real Money,
/// which was removed (migration RemoveRealMoney); a DB check constraint now refuses it. Never reuse it.
/// </summary>
public enum CurrencyType
{
    /// <summary>Simulated money. Users may top it up themselves, instantly, for testing the escrow flow.</summary>
    TestMoney = 0
}

/// <summary>What a <see cref="TransactionHistory"/> row records.</summary>
public enum WalletTransactionType
{
    /// <summary>Money added to the wallet: the Test Money self top-up.</summary>
    TopUp = 0,
    /// <summary>Money moved from the requester's wallet into escrow when a gig is posted.</summary>
    EscrowHold = 1,
    /// <summary>Escrowed money paid to the provider when the gig is completed.</summary>
    EscrowRelease = 2,
    /// <summary>Escrowed money returned to the requester when the gig is cancelled.</summary>
    EscrowRefund = 3
}
