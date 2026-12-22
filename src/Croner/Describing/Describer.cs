using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Croner.Describing;

/// <summary>Builds human-readable descriptions of cron patterns.</summary>
internal static class Describer
{
    /// <summary>Describes <paramref name="pattern"/> using <paramref name="lang"/>.</summary>
    public static string Describe(CronPattern pattern, ICronLanguage lang)
    {
        var parts = new List<string>();
        foreach (string part in new[]
                 {
                     DescribeTime(pattern, lang),
                     DescribeDay(pattern, lang),
                     DescribeMonth(pattern, lang),
                     DescribeYear(pattern, lang),
                 })
        {
            if (part.Length > 0)
            {
                parts.Add(part);
            }
        }

        string description = string.Join(", ", parts);
        if (description.Length > 0)
        {
            description = char.ToUpper(description[0], CultureInfo.InvariantCulture) + description.Substring(1) + ".";
        }
        return description;
    }

    // A component is "all set" if every possible value is included.
    private static bool IsAllSet(CronComponent c)
    {
        if (c.Step != 1)
        {
            return false;
        }
        int total = c.Max - c.Min + 1;
        if (total > 10000)
        {
            return c.FromWildcard;
        }
        return c.CountSetValues(CronBits.All) == total;
    }

    /// <summary>
    /// Whether the values of a component are exactly those of <c>*/step</c>, so it can be described as
    /// "every step". <c>0-10/2</c> and <c>*/15,7</c> also have a step but other values, so they are
    /// described by their values. Seconds, minutes, hours and months wrap around to their start, so a step is
    /// only "every step" when it divides the field: <c>*/21</c> minutes runs at 0, 21 and 42, and the gap from 42
    /// to the next 0 is 18 minutes, so its values are listed. Years are described separately.
    /// </summary>
    private static bool IsEveryStep(CronComponent c, List<int> vals)
    {
        if (c.Step <= 1 || (c.Max - c.Min + 1) % c.Step != 0)
        {
            return false;
        }
        int expected = c.Min;
        foreach (int v in vals)
        {
            if (v != expected)
            {
                return false;
            }
            expected += c.Step;
        }
        return expected > c.Max;
    }

    private static string DescribeTime(CronPattern p, ICronLanguage lang)
    {
        List<int> sec = p.Seconds.GetSetValues(CronBits.All);
        List<int> min = p.Minutes.GetSetValues(CronBits.All);
        List<int> hour = p.Hours.GetSetValues(CronBits.All);

        bool isDefaultSeconds = p.Seconds.Step == 1 && sec.Count == 1 && sec[0] == 0;
        bool isEverySecond = IsAllSet(p.Seconds);

        if (isEverySecond && IsAllSet(p.Minutes) && IsAllSet(p.Hours))
        {
            return lang.EverySecond;
        }
        if (isDefaultSeconds && IsAllSet(p.Minutes) && IsAllSet(p.Hours))
        {
            return lang.EveryMinute;
        }
        if (isDefaultSeconds && IsEveryStep(p.Minutes, min) && IsAllSet(p.Hours))
        {
            return lang.AtPhrase(lang.EveryXMinutes(p.Minutes.Step));
        }

        // Specific HH:MM time
        if (!isEverySecond && p.Hours.Step == 1 && hour.Count == 1 && p.Minutes.Step == 1 && min.Count == 1)
        {
            string time = lang.TimeOfDay(hour[0], min[0], null);
            if (!isDefaultSeconds)
            {
                if (IsEveryStep(p.Seconds, sec))
                {
                    return lang.AtTimeAndEveryXSeconds(time, p.Seconds.Step);
                }
                if (sec.Count == 1)
                {
                    return lang.AtTime(lang.TimeOfDay(hour[0], min[0], sec[0]));
                }
                return lang.AtTimeAtSecond(time, FormatNumberList(sec, lang));
            }
            return lang.AtTime(time);
        }

        // "* 0 * * *" -> "Every minute past hour 0"
        if (isDefaultSeconds && IsAllSet(p.Minutes) && !IsAllSet(p.Hours))
        {
            return lang.EveryPastPhrase(lang.EveryMinute, HourDescription(p, hour, lang));
        }

        // "* * 0 * * *" -> "Every second past hour 0"
        if (isEverySecond && IsAllSet(p.Minutes) && !IsAllSet(p.Hours))
        {
            return lang.EveryPastPhrase(lang.EverySecond, HourDescription(p, hour, lang));
        }

        var parts = new List<string>();
        if (isEverySecond)
        {
            parts.Add(lang.EverySecond);
        }
        else if (!isDefaultSeconds)
        {
            parts.Add(IsEveryStep(p.Seconds, sec)
                ? lang.EveryXSeconds(p.Seconds.Step)
                : lang.SecondPhrase(FormatNumberList(sec, lang)));
        }

        if (IsEveryStep(p.Minutes, min))
        {
            parts.Add(lang.EveryXMinutes(p.Minutes.Step));
        }
        else if (!IsAllSet(p.Minutes))
        {
            string minDesc = lang.MinutePhrase(FormatNumberList(min, lang));
            parts.Add(IsAllSet(p.Hours) && p.Hours.Step == 1 ? lang.MinutePastEveryHourPhrase(minDesc) : minDesc);
        }

        if (!IsAllSet(p.Hours))
        {
            parts.Add(IsEveryStep(p.Hours, hour)
                ? lang.EveryXHours(p.Hours.Step)
                : lang.HourPhrase(FormatNumberList(hour, lang)));
        }

        if (parts.Count == 0)
        {
            return lang.EveryMinute;
        }
        if (parts.Count > 1 && parts[0] == lang.EverySecond)
        {
            return string.Join(", ", parts);
        }
        return lang.AtPhrase(string.Join(", ", parts));
    }

    private static string HourDescription(CronPattern p, List<int> hour, ICronLanguage lang) =>
        IsEveryStep(p.Hours, hour)
            ? lang.EveryXHours(p.Hours.Step)
            : lang.PastHourPhrase(FormatNumberList(hour, lang));

    private static string FormatTextList(List<string> items, ICronLanguage lang) => items.Count switch
    {
        0 => "",
        1 => items[0],
        2 => $"{items[0]} {lang.ListConjunctionAnd} {items[1]}",
        _ => $"{string.Join(", ", items.Take(items.Count - 1))}{lang.SerialConjunctionAnd} {items[items.Count - 1]}",
    };

    private static string FormatNumberList(List<int> values, ICronLanguage lang)
    {
        if (values.Count == 0)
        {
            return "";
        }
        var sorted = values.OrderBy(v => v).ToList();
        var items = new List<string>();
        int i = 0;
        while (i < sorted.Count)
        {
            int start = sorted[i];
            int j = i;
            while (j + 1 < sorted.Count && sorted[j + 1] == sorted[j] + 1)
            {
                j++;
            }
            if (j > i + 1)
            {
                // Only create a range for 3 or more consecutive numbers
                items.Add(string.Create(CultureInfo.InvariantCulture, $"{start}-{sorted[j]}"));
            }
            else
            {
                for (int k = i; k <= j; k++)
                {
                    items.Add(sorted[k].ToString(CultureInfo.InvariantCulture));
                }
            }
            i = j + 1;
        }
        return FormatTextList(items, lang);
    }

    private static string DescribeDay(CronPattern p, ICronLanguage lang)
    {
        if (p.IsDayOfMonthWildcard && p.IsDayOfWeekWildcard)
        {
            return "";
        }

        string domDesc = DescribeDom(p, lang);
        if (!p.IsDayOfMonthWildcard && p.IsDayOfWeekWildcard)
        {
            return lang.OnPhrase(domDesc);
        }

        List<string> dowParts = DescribeDowParts(p, lang);
        string dowDesc = FormatTextList(dowParts, lang);
        if (p.IsDayOfMonthWildcard)
        {
            return lang.OnPhrase(dowDesc);
        }

        // One part can name several weekdays, "Monday and Friday", and a day is only one of them.
        bool severalDow = dowParts.Count > 1 || CountWeekdays(p) > 1;
        if (p.RequiresBothDayFields)
        {
            string final = severalDow ? lang.IfAlsoOneOfDaysOfWeek(dowDesc) : lang.IfAlsoDayOfWeek(dowDesc);
            return $"{lang.OnPhrase(domDesc)} {final}";
        }

        // "on day 1 or Monday and Friday" reads as if Monday and Friday were both needed, so several days
        // on either side get a clause of their own: "on day 1, and on Monday and Friday".
        if (severalDow || CountDaysOfMonth(p) > 1)
        {
            return $"{lang.OnPhrase(domDesc)}, {lang.ListConjunctionAnd} {lang.OnPhrase(dowDesc)}";
        }
        return $"{lang.OnPhrase(domDesc)} {lang.ListConjunctionOr} {dowDesc}";
    }

    /// <summary>The weekdays the day-of-week field names, with or without <c>#n</c> or <c>L</c>.</summary>
    private static int CountWeekdays(CronPattern p)
    {
        int count = 0;
        for (int day = 0; day < 7; day++)
        {
            if (p.DaysOfWeek.HasAnyBit(day))
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>The days the day-of-month field names: plain days, nearest weekdays, <c>L</c> and <c>LW</c>.</summary>
    private static int CountDaysOfMonth(CronPattern p) =>
        p.DaysOfMonth.CountSetValues(CronBits.All)
        + p.DaysOfMonth.CountSetValues(CronBits.ClosestWeekday)
        + (p.DaysOfMonth.IsFeatureEnabled(CronBits.Last) ? 1 : 0)
        + (p.DaysOfMonth.IsFeatureEnabled(CronBits.ClosestWeekday) ? 1 : 0);

    private static string DescribeDom(CronPattern p, ICronLanguage lang)
    {
        var parts = new List<string>();
        List<int> regular = p.DaysOfMonth.GetSetValues(CronBits.All);
        if (regular.Count > 0)
        {
            parts.Add(lang.DayPhrase(FormatNumberList(regular, lang)));
        }
        if (p.DaysOfMonth.IsFeatureEnabled(CronBits.Last))
        {
            parts.Add(lang.TheLastDayOfTheMonth);
        }
        if (p.DaysOfMonth.IsFeatureEnabled(CronBits.ClosestWeekday))
        {
            parts.Add(lang.TheLastWorkingDayOfTheMonth);
        }
        List<int> weekdays = p.DaysOfMonth.GetSetValues(CronBits.ClosestWeekday);
        if (weekdays.Count > 0)
        {
            parts.Add(lang.TheWeekdayNearestDay(FormatNumberList(weekdays, lang)));
        }
        return FormatTextList(parts, lang);
    }

    private static List<string> DescribeDowParts(CronPattern p, ICronLanguage lang)
    {
        var parts = new List<string>();
        IReadOnlyList<string> names = lang.DayOfWeekNames;
        string Name(int v) => names[v % 7];

        List<int> last = p.DaysOfWeek.GetSetValues(CronBits.Last);
        if (last.Count > 0)
        {
            parts.Add(lang.TheLastWeekdayOfTheMonth(FormatTextList(last.Select(Name).ToList(), lang)));
        }

        for (int i = 0; i < CronBits.NthBits.Length; i++)
        {
            List<int> values = p.DaysOfWeek.GetSetValues(CronBits.NthBits[i]);
            if (values.Count > 0)
            {
                parts.Add(lang.TheNthWeekdayOfTheMonth(i + 1, FormatTextList(values.Select(Name).ToList(), lang)));
            }
        }

        List<int> regular = p.DaysOfWeek.GetSetValues(CronBits.All);
        if (regular.Count > 0)
        {
            parts.Add(FormatTextList(regular.Select(Name).ToList(), lang));
        }
        return parts;
    }

    private static string DescribeMonth(CronPattern p, ICronLanguage lang)
    {
        if (IsAllSet(p.Months))
        {
            return "";
        }
        List<int> values = p.Months.GetSetValues(CronBits.All);
        if (IsEveryStep(p.Months, values))
        {
            return lang.InPhrase(lang.EveryXMonths(p.Months.Step));
        }
        List<string> list = values.Select(v => lang.MonthNames[v - 1]).ToList();
        return lang.InPhrase(FormatTextList(list, lang));
    }

    private static string DescribeYear(CronPattern p, ICronLanguage lang)
    {
        if (IsAllSet(p.Years))
        {
            return "";
        }
        if (p.Years.Step > 1)
        {
            return lang.InPhrase(lang.EveryXYears(p.Years.Step));
        }
        return lang.InPhrase(lang.YearPhrase(FormatNumberList(p.Years.GetSetValues(CronBits.All), lang)));
    }
}
