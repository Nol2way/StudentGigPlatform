using Microsoft.Extensions.Localization;
using StudentGigPlatform.Services;

namespace StudentGigPlatform;

/// <summary>Presentation-side helper: turns a service's error key into text in the user's language.</summary>
public static class ServiceResultExtensions
{
    public static string LocalizedError(this ServiceResult result, IStringLocalizer localizer) =>
        result.ErrorKey is null ? string.Empty : localizer[result.ErrorKey, result.ErrorArgs].Value;
}
