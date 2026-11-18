using StudentGigPlatform.Models;

namespace StudentGigPlatform.Services;

// Input DTOs ("commands") of the service layer.
//
// WHY not pass the ViewModels straight into the services?
//   ViewModels belong to the presentation layer: they carry display attributes, validation messages
//   and fields that exist only for the form (e.g. AvailableCredits). If a service accepted them, the
//   business layer would depend on the UI layer. The controller maps ViewModel -> command instead,
//   so the dependency points one way only: Controllers -> Services -> Models.

/// <summary>Everything the escrow engine needs to post a gig.
/// <paramref name="Currency"/>: null = pay in credits; otherwise the money wallet that funds the escrow.</summary>
public sealed record CreateGigCommand(string Title, string Description, string? Category, int Reward, CurrencyType? Currency = null)
{
    public const int MinReward = 1;
    public const int MaxReward = 10_000;
}

/// <summary>Everything needed to apply to a gig.</summary>
public sealed record ApplyToGigCommand(int GigId, string? Message);
