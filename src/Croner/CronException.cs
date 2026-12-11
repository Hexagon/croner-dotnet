using System;

namespace Croner;

/// <summary>
/// The kind of failure a <see cref="CronException"/> represents.
/// </summary>
public enum CronErrorKind
{
    /// <summary>The pattern string provided was empty.</summary>
    EmptyPattern,

    /// <summary>Encountered an invalid date while parsing or evaluating a cron pattern.</summary>
    InvalidDate,

    /// <summary>Encountered an invalid time while parsing or evaluating a cron pattern.</summary>
    InvalidTime,

    /// <summary>
    /// The search for the next or previous matching time exceeded a reasonable limit,
    /// typically because the pattern never matches (for example <c>0 0 30 2 *</c>).
    /// </summary>
    SearchLimitExceeded,

    /// <summary>The cron pattern provided is invalid, for example it has the wrong number of fields.</summary>
    InvalidPattern,

    /// <summary>The pattern contains characters that are not allowed.</summary>
    IllegalCharacter,

    /// <summary>A single field of the pattern is invalid, for example a value is out of range.</summary>
    InvalidField,
}

/// <summary>A field of a cron pattern.</summary>
public enum CronField
{
    /// <summary>The seconds field.</summary>
    Second,

    /// <summary>The minutes field.</summary>
    Minute,

    /// <summary>The hours field.</summary>
    Hour,

    /// <summary>The day-of-month field.</summary>
    DayOfMonth,

    /// <summary>The month field.</summary>
    Month,

    /// <summary>The day-of-week field.</summary>
    DayOfWeek,

    /// <summary>The year field.</summary>
    Year,
}

/// <summary>
/// Thrown when a cron pattern cannot be parsed or evaluated.
/// </summary>
public sealed class CronException : Exception
{
    /// <summary>Creates a new <see cref="CronException"/>.</summary>
    public CronException(CronErrorKind kind, string? detail = null)
        : base(FormatMessage(kind, detail, null, null))
    {
        Kind = kind;
        Detail = detail;
    }

    /// <summary>Creates a new <see cref="CronException"/> about one field of a pattern.</summary>
    /// <param name="kind">The kind of failure.</param>
    /// <param name="detail">Additional detail about the failure.</param>
    /// <param name="field">The field the failure is about.</param>
    /// <param name="value">The field as written in the pattern.</param>
    public CronException(CronErrorKind kind, string? detail, CronField field, string value)
        : base(FormatMessage(kind, detail, field, value))
    {
        Kind = kind;
        Detail = detail;
        Field = field;
        Value = value;
    }

    /// <summary>The kind of failure.</summary>
    public CronErrorKind Kind { get; }

    /// <summary>Additional detail about the failure, if any.</summary>
    public string? Detail { get; }

    /// <summary>
    /// The field of the pattern the failure is about, such as <see cref="CronField.Minute"/> for <c>61 * * * *</c>,
    /// or <c>null</c> when it is not about one field (a wrong number of fields, an unknown nickname, a search).
    /// </summary>
    public CronField? Field { get; }

    /// <summary>The field as written in the pattern, such as <c>61</c>, when <see cref="Field"/> is set.</summary>
    public string? Value { get; }

    private static string FormatMessage(CronErrorKind kind, string? detail, CronField? field, string? value) =>
        field is CronField f ? $"{FormatMessage(kind, detail)} ({FieldName(f)} field: '{value}')" : FormatMessage(kind, detail);

    private static string FieldName(CronField field) => field switch
    {
        CronField.Second => "second",
        CronField.Minute => "minute",
        CronField.Hour => "hour",
        CronField.DayOfMonth => "day-of-month",
        CronField.Month => "month",
        CronField.DayOfWeek => "day-of-week",
        _ => "year",
    };

    private static string FormatMessage(CronErrorKind kind, string? detail) => kind switch
    {
        CronErrorKind.SearchLimitExceeded => "No matching time was found within the search limits.",
        CronErrorKind.EmptyPattern => "The pattern is empty.",
        CronErrorKind.InvalidDate => "Encountered an invalid date.",
        CronErrorKind.InvalidTime => "Encountered an invalid time.",
        CronErrorKind.InvalidPattern => $"Invalid pattern: {detail}",
        CronErrorKind.IllegalCharacter => $"Pattern contains an illegal character: {detail}",
        CronErrorKind.InvalidField => $"Invalid field: {detail}",
        _ => detail ?? kind.ToString(),
    };
}
