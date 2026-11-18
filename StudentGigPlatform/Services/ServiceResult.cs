using System.Globalization;

namespace StudentGigPlatform.Services;

/// <summary>
/// Outcome of a business operation. Expected failures (business-rule violations such as
/// "not enough credits") are returned, not thrown, so controllers can show a friendly message.
/// Unexpected failures (DB down, bugs) still throw and hit the global error handler.
///
/// WHY a message KEY + arguments instead of a ready-made sentence?
///   Choosing the language is a presentation concern. A service that called IStringLocalizer would
///   depend on the current request's culture, i.e. on the UI. Services therefore only say WHAT went
///   wrong (an English template, which doubles as the resource key, plus its arguments); the
///   controller or hub translates it with <c>result.LocalizedError(localizer)</c>.
/// </summary>
public class ServiceResult
{
    public bool Succeeded { get; }

    /// <summary>English message template, e.g. "Message cannot exceed {0} characters.". Also the resource key.</summary>
    public string? ErrorKey { get; }

    /// <summary>Values for the template's {0}, {1}, ... placeholders.</summary>
    public object[] ErrorArgs { get; }

    /// <summary>The message in English (for logs and tests). The UI shows the localized version instead.</summary>
    public string? Error => ErrorKey is null ? null : string.Format(CultureInfo.InvariantCulture, ErrorKey, ErrorArgs);

    protected ServiceResult(bool succeeded, string? errorKey, object[]? errorArgs)
    {
        Succeeded = succeeded;
        ErrorKey = errorKey;
        ErrorArgs = errorArgs ?? Array.Empty<object>();
    }

    public static ServiceResult Ok() => new(true, null, null);
    public static ServiceResult Fail(string errorKey, params object[] args) => new(false, errorKey, args);
}

public sealed class ServiceResult<T> : ServiceResult
{
    public T? Value { get; }

    private ServiceResult(bool succeeded, T? value, string? errorKey, object[]? errorArgs) : base(succeeded, errorKey, errorArgs) => Value = value;

    public static ServiceResult<T> Ok(T value) => new(true, value, null, null);
    public static new ServiceResult<T> Fail(string errorKey, params object[] args) => new(false, default, errorKey, args);
}
