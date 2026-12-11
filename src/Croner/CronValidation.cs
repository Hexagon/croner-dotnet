namespace Croner;

/// <summary>
/// The result of <see cref="Cron.Validate"/>: whether a pattern is valid, and if not, why.
/// </summary>
public sealed class CronValidation
{
    private static readonly CronValidation ValidResult = new(null);

    private CronValidation(CronException? error)
    {
        Error = error;
    }

    internal static CronValidation Valid => ValidResult;

    internal static CronValidation Invalid(CronException error) => new(error);

    /// <summary>Whether the pattern is valid.</summary>
    public bool IsValid => Error is null;

    /// <summary>The exception <see cref="Cron.Parse"/> throws for the pattern, or <c>null</c> when it is valid.</summary>
    public CronException? Error { get; }

    /// <summary>Why the pattern is invalid, or <c>null</c> when it is valid. The same as <see cref="Error"/>'s message.</summary>
    public string? Message => Error?.Message;

    /// <summary>The kind of failure, or <c>null</c> when the pattern is valid.</summary>
    public CronErrorKind? Kind => Error?.Kind;

    /// <summary>The field the failure is about, if it is about one field. See <see cref="CronException.Field"/>.</summary>
    public CronField? Field => Error?.Field;

    /// <summary>The field as written in the pattern, when <see cref="Field"/> is set.</summary>
    public string? Value => Error?.Value;

    /// <inheritdoc />
    public override string ToString() => IsValid ? "Valid" : $"Invalid: {Message}";
}
