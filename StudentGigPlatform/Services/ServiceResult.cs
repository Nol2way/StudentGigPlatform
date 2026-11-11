namespace StudentGigPlatform.Services;

/// <summary>
/// Outcome of a business operation. Expected failures (business-rule violations such as
/// "not enough credits") are returned, not thrown, so controllers can show a friendly message.
/// Unexpected failures (DB down, bugs) still throw and hit the global error handler.
/// </summary>
public class ServiceResult
{
    public bool Succeeded { get; }
    public string? Error { get; }

    protected ServiceResult(bool succeeded, string? error)
    {
        Succeeded = succeeded;
        Error = error;
    }

    public static ServiceResult Ok() => new(true, null);
    public static ServiceResult Fail(string error) => new(false, error);
}

public sealed class ServiceResult<T> : ServiceResult
{
    public T? Value { get; }

    private ServiceResult(bool succeeded, T? value, string? error) : base(succeeded, error) => Value = value;

    public static ServiceResult<T> Ok(T value) => new(true, value, null);
    public static new ServiceResult<T> Fail(string error) => new(false, default, error);
}
