using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static Croner.Tests.H;

namespace Croner.Tests;

/// <summary>
/// Fixes and additions shared with croner for JavaScript 11.2 (unreleased at the time of writing). The cases are
/// ported from its test suite and issues.
/// </summary>
public class Parity112Tests
{
    private const string Stockholm = "Europe/Stockholm";

    private static DateTimeOffset Utc(int y, int mo, int d, int h = 0, int mi = 0, int s = 0, int ms = 0) =>
        new(y, mo, d, h, mi, s, ms, TimeSpan.Zero);

    private static IEnumerable<string> Days(string pattern, int count) =>
        Cron.Parse(pattern).GetNextOccurrences(Utc(2026, 11, 30, 23), TimeZoneInfo.Utc).Take(count).Select(d => d.ToString("yyyy-MM-dd"));

    // ------------------------------------------------------------ a day field whose first list item is * (croner #477)

    [Fact]
    public void DayFieldWithLeadingWildcardIsUnrestricted()
    {
        // OCPS 1.0 section 6.1: the first list item decides, so these combine like "*"
        Assert.Equal(new[] { "2026-12-07", "2026-12-14", "2026-12-21" }, Days("0 12 *,1 * MON", 3));
        Assert.Equal(new[] { "2026-12-01", "2027-01-01", "2027-02-01" }, Days("0 12 1 * *,MON", 3));
        Assert.Equal(new[] { "2026-12-07", "2026-12-14" }, Days("0 12 ?,1 * MON", 2));
        Assert.True(Cron.Parse("0 12 *,1 * MON").Pattern.IsDayOfMonthWildcard);
        Assert.True(Cron.Parse("0 12 1 * *,MON").Pattern.IsDayOfWeekWildcard);

        // A * later in the list leaves the field restricted, and it matches every day: OR runs every day
        Assert.Equal(new[] { "2026-12-01", "2026-12-02", "2026-12-03" }, Days("0 12 1,* * MON", 3));
        Assert.Equal(new[] { "2026-12-01", "2026-12-02", "2026-12-03" }, Days("0 12 L,* * MON", 3));
        Assert.False(Cron.Parse("0 12 1,* * MON").Pattern.IsDayOfMonthWildcard);
    }

    [Theory]
    [InlineData("*,5 * * * *")]
    [InlineData("0 *,12 * * *")]
    [InlineData("0 0 *,12 * * *")]
    [InlineData("0 0 * *,JAN *")]
    public void WildcardInAListMatchesEveryValue(string pattern)
    {
        var cron = Cron.Parse(pattern);
        Assert.Equal(Cron.Parse(pattern.Replace("*,5", "*").Replace("*,12", "*").Replace("*,JAN", "*")).GetNextOccurrences(Utc(2026, 1, 1), TimeZoneInfo.Utc).Take(5),
            cron.GetNextOccurrences(Utc(2026, 1, 1), TimeZoneInfo.Utc).Take(5));
    }

    // ------------------------------------------------------------ describe (croner #493, #495)

    [Theory]
    // OR: several days on either side get a clause of their own
    [InlineData("0 0 1 * MON,FRI", "At 00:00, on day 1, and on Monday and Friday.")]
    [InlineData("0 0 1 * MON-FRI", "At 00:00, on day 1, and on Monday, Tuesday, Wednesday, Thursday, and Friday.")]
    [InlineData("0 0 1,15 * FRI", "At 00:00, on day 1 and 15, and on Friday.")]
    [InlineData("0 0 1,15 3 5L,1#1", "At 00:00, on day 1 and 15, and on the last Friday of the month and the 1st Monday of the month, in March.")]
    // A single day and a single weekday keep "or"
    [InlineData("0 0 15 * FRI", "At 00:00, on day 15 or Friday.")]
    // AND: a day is only one of several weekdays
    [InlineData("0 0 1 * +MON,FRI", "At 00:00, on day 1 (if it is also one of: Monday and Friday).")]
    [InlineData("0 0 1 * +MON-FRI", "At 00:00, on day 1 (if it is also one of: Monday, Tuesday, Wednesday, Thursday, and Friday).")]
    [InlineData("0 0 1 * +FRI", "At 00:00, on day 1 (if it is also Friday).")]
    public void DescribeDayCombinations(string pattern, string expected) =>
        Assert.Equal(expected, Cron.Parse(pattern).Describe());

    [Fact]
    public void DescribeDayCombinationsInSwedish()
    {
        Assert.Equal("Klockan 00:00, på dag 1, och på måndag och fredag.", Cron.Parse("0 0 1 * MON,FRI").Describe(Describing.Swedish.Instance));
        Assert.Equal("Klockan 00:00, på dag 1, och på måndag, tisdag, onsdag, torsdag och fredag.",
            Cron.Parse("0 0 1 * MON-FRI").Describe(Describing.Swedish.Instance));
    }

    [Fact]
    public void DescribeAndWithSeveralNthWeekdays() =>
        Assert.Equal("At 00:00, on day 1 (if it is also one of: the 2nd Monday and Friday of the month).",
            Cron.Parse("0 0 1 * MON#2,FRI#2", new CronParserOptions { RequireBothDayFields = true }).Describe());

    // ------------------------------------------------------------ Validate, and errors about one field (croner #489, #497)

    [Theory]
    [InlineData("61 * * * *", CronField.Minute, "61")]
    [InlineData("0 61 * * * *", CronField.Minute, "61")]
    [InlineData("60 0 * * * *", CronField.Second, "60")]
    [InlineData("0 24 * * *", CronField.Hour, "24")]
    [InlineData("0 0 32 * *", CronField.DayOfMonth, "32")]
    [InlineData("0 0 0 * *", CronField.DayOfMonth, "0")]
    [InlineData("0 0 32W * *", CronField.DayOfMonth, "32W")]
    [InlineData("0 0 5L * *", CronField.DayOfMonth, "5L")]
    [InlineData("0 0 * 13 *", CronField.Month, "13")]
    [InlineData("0 0 * jan6 *", CronField.Month, "jan6")]
    [InlineData("0 0 * * 8", CronField.DayOfWeek, "8")]
    [InlineData("0 0 * * mon#6", CronField.DayOfWeek, "mon#6")]
    [InlineData("0 0 * * MONX", CronField.DayOfWeek, "MONX")]
    [InlineData("0 0 * * +", CronField.DayOfWeek, "+")]
    [InlineData("*/0 * * * *", CronField.Minute, "*/0")]
    [InlineData("0 0 5#2 * *", CronField.DayOfMonth, "5#2")]
    [InlineData("0 0 0 1 1 * 5001", CronField.Year, "5001")]
    [InlineData("0 0 0 1 1 * 4999-5005/10", CronField.Year, "4999-5005/10")]
    public void ErrorsAboutOneFieldNameIt(string pattern, CronField field, string value)
    {
        var ex = Assert.Throws<CronException>(() => Cron.Parse(pattern));
        Assert.Equal(field, ex.Field);
        Assert.Equal(value, ex.Value);
        Assert.Contains($"'{value}'", ex.Message);

        CronValidation result = Cron.Validate(pattern);
        Assert.False(result.IsValid);
        Assert.Equal(field, result.Field);
        Assert.Equal(value, result.Value);
        Assert.Equal(ex.Message, result.Message);
        Assert.Equal(ex.Kind, result.Kind);
    }

    [Theory]
    [InlineData("* * *")]
    [InlineData("* * * * * * * *")]
    [InlineData("@reboot")]
    [InlineData("")]
    [InlineData(null)]
    public void ErrorsAboutThePatternHaveNoField(string? pattern)
    {
        CronValidation result = Cron.Validate(pattern);
        Assert.False(result.IsValid);
        Assert.Null(result.Field);
        Assert.Null(result.Value);
        Assert.NotNull(result.Message);
    }

    [Theory]
    [InlineData("0 0 * * MON-FRI")]
    [InlineData("0 0 L,LW * *")]
    [InlineData("0 0 * * FRI#2")]
    [InlineData("@daily")]
    [InlineData("0 0 31 2 *")]
    public void ValidPatterns(string pattern)
    {
        CronValidation result = Cron.Validate(pattern);
        Assert.True(result.IsValid);
        Assert.Null(result.Error);
        Assert.Null(result.Message);
    }

    [Fact]
    public void ValidateUsesTheParserOptions()
    {
        Assert.False(Cron.Validate("0 0 * * 0", new CronParserOptions { QuartzWeekdays = true }).IsValid);
        Assert.True(Cron.Validate("0 0 * * SAT-SUN", new CronParserOptions { QuartzWeekdays = true }).IsValid);
        Assert.False(Cron.Validate("0 0 0 * * *", new CronParserOptions { Seconds = SecondsMode.Disallowed }).IsValid);
    }

    // Stepped ranges whose step skips past an end that is out of range (croner #488)
    [Theory]
    [InlineData("50-99/55 * * * *")]
    [InlineData("0 20-35/20 * * *")]
    [InlineData("0 0 25-40/20 * *")]
    [InlineData("0 0 1 10-15/10 *")]
    [InlineData("0 0 * * 5-9/5")]
    public void SteppedRangeEndIsValidated(string pattern) =>
        Assert.False(Cron.Validate(pattern).IsValid);

    [Fact]
    public void SteppedRangesEndingInSundayStayValid()
    {
        Assert.True(Cron.Validate("0 0 * * 5-7/3").IsValid);
        Assert.True(Cron.Validate("0 0 * * SAT-SUN/2", new CronParserOptions { QuartzWeekdays = true }).IsValid);
        Assert.False(Cron.Validate("0 0 * * 7-8/2", new CronParserOptions { QuartzWeekdays = true }).IsValid);
    }

    // ------------------------------------------------------------ DayOffset in calendar days (croner #499)

    private static CronJob InStockholm(string pattern, int dayOffset) =>
        new(pattern, new CronJobOptions { TimeZone = Tz(Stockholm), DayOffset = dayOffset });

    [Fact]
    public void DayOffsetKeepsTheWallClockTimeAcrossSpringForward()
    {
        // The day before each midnight: 29 and 30 March at 00:00 CET, 31 March at 00:00 CEST
        var job = InStockholm("0 0 * * *", -1);
        Assert.Equal(new[] { Utc(2025, 3, 28, 23), Utc(2025, 3, 29, 23), Utc(2025, 3, 30, 22) },
            job.GetNextRuns(Utc(2025, 3, 28, 11)).Take(3));
        Assert.Equal(new[] { Utc(2025, 3, 30, 22), Utc(2025, 3, 29, 23), Utc(2025, 3, 28, 23) },
            job.GetPreviousRuns(Utc(2025, 3, 31, 12)).Take(3));
    }

    [Fact]
    public void DayOffsetKeepsTheWallClockTimeAcrossFallBack()
    {
        // 26 October at 00:00 CEST, not 01:00
        Assert.Equal(Utc(2025, 10, 25, 22), InStockholm("0 0 * * *", -1).GetNextRun(Utc(2025, 10, 25, 10)));
        Assert.Equal(new[] { Utc(2025, 10, 25, 22), Utc(2025, 10, 26, 23) },
            InStockholm("0 0 * * *", 1).GetNextRuns(Utc(2025, 10, 25, 10)).Take(2));
    }

    [Fact]
    public void DayOffsetAppliesTheDstRulesOnTheDayTheJobRuns()
    {
        // A fixed-time job whose run lands in the gap on 30 March runs at its end, 03:00 CEST
        Assert.Equal(new[] { Utc(2025, 3, 29, 1, 30), Utc(2025, 3, 30, 1), Utc(2025, 3, 31, 0, 30) },
            InStockholm("30 2 * * *", -1).GetNextRuns(Utc(2025, 3, 28, 11)).Take(3));

        // An interval job skips the times in the gap
        Assert.Equal(new[] { Utc(2025, 3, 29, 1), Utc(2025, 3, 29, 1, 30), Utc(2025, 3, 31, 0) },
            InStockholm("0,30 2 * * *", -1).GetNextRuns(Utc(2025, 3, 29)).Take(3));

        // A repeated time runs once for a fixed-time job, at its first occurrence ...
        Assert.Equal(new[] { Utc(2025, 10, 26, 0, 30), Utc(2025, 10, 27, 1, 30) },
            InStockholm("30 2 * * *", 1).GetNextRuns(Utc(2025, 10, 25, 12)).Take(2));

        // ... and on both occurrences for an interval job
        Assert.Equal(new[] { Utc(2025, 10, 26, 0), Utc(2025, 10, 26, 0, 30), Utc(2025, 10, 26, 1), Utc(2025, 10, 26, 1, 30) },
            InStockholm("0,30 2 * * *", 1).GetNextRuns(Utc(2025, 10, 25, 12)).Take(4));
        Assert.Equal(new[] { Utc(2025, 10, 26, 1, 30), Utc(2025, 10, 26, 1), Utc(2025, 10, 26, 0, 30), Utc(2025, 10, 26, 0) },
            InStockholm("0,30 2 * * *", 1).GetPreviousRuns(Utc(2025, 10, 26, 12)).Take(4));
    }

    [Fact]
    public void DayOffsetWithStartAtAndStopAtComparesRunTimes()
    {
        var job = new CronJob("0 0 * * *", new CronJobOptions
        {
            TimeZone = Tz(Stockholm),
            DayOffset = -1,
            StartAt = Utc(2025, 3, 29, 23), // 30 March 00:00 CET, the run for the match on the 31st
            StopAt = Utc(2025, 3, 31, 22),
        });
        Assert.Equal(new[] { Utc(2025, 3, 29, 23), Utc(2025, 3, 30, 22) }, job.GetNextRuns(Utc(2025, 3, 1)));
    }

    [Fact]
    public void DayOffsetDoesNotChangeWhatMatches()
    {
        var job = InStockholm("0 0 * * MON", -1);
        Assert.True(job.IsMatch(At(Stockholm, 2025, 3, 31)));
        Assert.False(job.IsMatch(At(Stockholm, 2025, 3, 30)));
    }

    [Fact]
    public void DayOffsetWithAUtcOffsetAcrossALeapDay()
    {
        var job = new CronJob("0 12 1 3 *", new CronJobOptions { UtcOffset = TimeSpan.FromHours(2), DayOffset = -1 });
        Assert.Equal(new DateTimeOffset(2028, 2, 29, 12, 0, 0, TimeSpan.FromHours(2)), job.GetNextRun(Utc(2028, 1, 1)));
    }

    [Fact]
    public void DayOffsetMovesOneOffJobsInCalendarDays()
    {
        var clock = new ManualTime(Utc(2025, 3, 1));
        var options = new CronJobOptions { TimeZone = Tz(Stockholm), DayOffset = -1, TimeProvider = clock };

        // 31 March 12:00 CEST, run on 30 March 12:00 CEST
        var job = new CronJob(At(Stockholm, 2025, 3, 31, 12), options);
        Assert.Equal(Utc(2025, 3, 30, 10), job.GetNextRun());
        Assert.Equal(At(Stockholm, 2025, 3, 31, 12), job.RunOnceAt);
        Assert.True(job.IsMatch(At(Stockholm, 2025, 3, 31, 12)));

        // 31 March 02:30 CEST, a day earlier is in the gap: run at its end, 03:00 CEST
        Assert.Equal(Utc(2025, 3, 30, 1), new CronJob(At(Stockholm, 2025, 3, 31, 2, 30), options).GetNextRun());
        Assert.Equal(Utc(2025, 3, 30, 1), new CronJob(At(Stockholm, 2025, 3, 31, 2, 30), options).GetPreviousRuns(Utc(2025, 4, 1)).Single());
    }

    // ------------------------------------------------------------ MinimumInterval and StartAt (croner #480, #490, #494)

    private static CronJob Interval(string pattern, int seconds, DateTimeOffset startAt, TimeProvider clock) =>
        new(pattern, new CronJobOptions
        {
            TimeZone = TimeZoneInfo.Utc,
            MinimumInterval = TimeSpan.FromSeconds(seconds),
            StartAt = startAt,
            TimeProvider = clock,
        });

    [Fact]
    public void IntervalWithAPastStartAtDoesNotSkipTheNextMatch()
    {
        var clock = new ManualTime(Utc(2026, 12, 3, 23, 58));
        var job = Interval("0 0 0 * * *", 3600, Utc(2026, 12, 3, 21, 58, 56, 770), clock);
        Assert.Equal(Utc(2026, 12, 4), job.GetNextRun());
    }

    [Fact]
    public void IntervalWithAFutureStartAtRunsAtTheFirstMatch()
    {
        var clock = new ManualTime(Utc(2026, 12, 9));
        var job = Interval("0 0 12 * * *", 3600, Utc(2026, 12, 12, 10, 30), clock);
        Assert.Equal(Utc(2026, 12, 12, 12), job.GetNextRun());
        Assert.Equal(new[] { Utc(2026, 12, 12, 12), Utc(2026, 12, 13, 12) }, job.GetNextRuns().Take(2));
        Assert.Equal(TimeSpan.FromHours(84), job.GetTimeToNextRun());

        // The pattern matching startAt runs there
        Assert.Equal(Utc(2026, 12, 12, 10, 30), Interval("* * * * * *", 3600, Utc(2026, 12, 12, 10, 30), clock).GetNextRun());
    }

    [Fact]
    public void IntervalCountsFromTheFirstMatchAfterStartAt()
    {
        // startAt 10:30 has passed, but the first match, 11:00, has not
        var clock = new ManualTime(Utc(2026, 12, 12, 10, 45));
        var job = Interval("0 0 * * * *", 7200, Utc(2026, 12, 12, 10, 30), clock);
        Assert.Equal(Utc(2026, 12, 12, 11), job.GetNextRun());
        Assert.Equal(Utc(2026, 12, 12, 11), job.GetNextRun(Utc(2026, 12, 12, 9)));

        // Once it has, the interval counts from there
        clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(Utc(2026, 12, 12, 13), job.GetNextRun());
    }

    [Fact]
    public void NextRunsFromATimeAfterStartAtStayOnTheStartAtGrid()
    {
        // croner #527, #534: the job runs at 01:00, 03:00, 05:00 and so on Stockholm time, so searching from 02:00
        // gives 03:00, not 02:00 plus the interval
        var job = new CronJob("0 * * * *", new CronJobOptions
        {
            TimeZone = Tz("Europe/Stockholm"),
            MinimumInterval = TimeSpan.FromHours(2),
            StartAt = new DateTimeOffset(2026, 6, 1, 1, 0, 0, TimeSpan.FromHours(2)),
        });
        Assert.Equal(new[] { Utc(2026, 6, 1, 1), Utc(2026, 6, 1, 3), Utc(2026, 6, 1, 5) }, job.GetNextRuns(Utc(2026, 6, 1)).Take(3));
        Assert.Equal(Utc(2026, 6, 1, 1), job.GetNextRun(Utc(2026, 6, 1)));
        Assert.Equal(TimeSpan.FromHours(1), job.GetTimeToNextRun(Utc(2026, 6, 1)));

        // Searching from before startAt gives the same grid
        Assert.Equal(new[] { Utc(2026, 5, 31, 23), Utc(2026, 6, 1, 1), Utc(2026, 6, 1, 3) }, job.GetNextRuns(Utc(2026, 5, 31, 20)).Take(3));
    }

    [Theory]
    [InlineData(10, null, new[] { 1, 8, 18, 28 })]
    [InlineData(10, 1, new[] { 1, 8, 21, 31 })]
    [InlineData(60, null, new[] { 1, 8, 68, 128 })]
    public async Task TheIntervalCountsFromAManualTrigger(int intervalSeconds, int? startAtSecond, int[] expected)
    {
        // croner #551: a run by TriggerAsync() moves a waiting run that would come less than the interval after it
        var start = Utc(2025, 1, 1);
        var clock = new ManualTime(start);
        var runs = new List<int>();
        using var job = new CronJob("* * * * * *", _ => runs.Add((int)(clock.GetUtcNow() - start).TotalSeconds), new CronJobOptions
        {
            TimeZone = TimeZoneInfo.Utc,
            MinimumInterval = TimeSpan.FromSeconds(intervalSeconds),
            StartAt = startAtSecond is int s ? start.AddSeconds(s) : null,
            TimeProvider = clock,
        });
        clock.Advance(TimeSpan.FromSeconds(8));
        await job.TriggerAsync();
        DateTimeOffset? next = job.GetNextRun();
        clock.Advance(TimeSpan.FromSeconds(expected[3] - 8));
        Assert.Equal(expected, runs);
        if (startAtSecond is null)
        {
            Assert.Equal(start.AddSeconds(expected[2]), next);
        }
    }

    [Fact]
    public async Task NextRunCountsTheIntervalFromTheLastRun()
    {
        // croner #542
        var start = Utc(2026, 3, 7, 12);
        var clock = new ManualTime(start);
        var job = new CronJob("* * * * * *", new CronJobOptions { TimeZone = TimeZoneInfo.Utc, MinimumInterval = TimeSpan.FromSeconds(5), TimeProvider = clock });
        await job.TriggerAsync();

        // The run is at 12:00:05, five seconds after the last one, wherever in between we ask
        foreach (int elapsed in new[] { 0, 2, 4 })
        {
            clock.Set(start.AddSeconds(elapsed));
            Assert.Equal(start.AddSeconds(5), job.GetNextRun());
            Assert.Equal(TimeSpan.FromSeconds(5 - elapsed), job.GetTimeToNextRun());
            Assert.Equal(job.GetNextRun(), job.GetNextRuns().First());
        }

        // Once that time has passed, as when the job is paused, the interval counts from now, as the scheduler does
        clock.Set(start.AddSeconds(12));
        Assert.Equal(start.AddSeconds(17), job.GetNextRun());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(120)]
    public async Task NextRunsWithoutATimeStartsFromNow(int intervalSeconds)
    {
        // croner #543
        var start = Utc(2026, 3, 7, 12);
        var clock = new ManualTime(start);
        var job = new CronJob("0 * * * * *", new CronJobOptions { TimeZone = TimeZoneInfo.Utc, MinimumInterval = TimeSpan.FromSeconds(intervalSeconds), TimeProvider = clock });
        await job.TriggerAsync();

        // The last run was half an hour ago, as when the job has been paused
        clock.Set(start.AddMinutes(30).AddSeconds(20));
        var runs = job.GetNextRuns().Take(3).ToArray();
        Assert.Equal(job.GetNextRun(), runs[0]);
        Assert.True(runs[0] > clock.GetUtcNow());
        Assert.Equal(runs[0].AddMinutes(intervalSeconds == 0 ? 1 : 2), runs[1]);
    }

    [Fact]
    public void IntervalWithAPastStartAtGivesTheSameRunsAsANewJob()
    {
        var zone = Tz("America/New_York");
        var startAt = new DateTimeOffset(2026, 3, 7, 0, 0, 0, TimeSpan.FromHours(-5));
        var clock = new ManualTime(new DateTimeOffset(2026, 3, 7, 12, 0, 0, TimeSpan.FromHours(-5)));
        CronJob Make() => new("*/7 * * * * *", new CronJobOptions
        {
            TimeZone = zone,
            MinimumInterval = TimeSpan.FromSeconds(50),
            StartAt = startAt,
            TimeProvider = clock,
        });

        CronJob job = Make();
        // Forward across the DST change on 8 March, then back, then forward again
        foreach (TimeSpan step in new[] { 3, 5, 7, 11, 13 }.Select(s => TimeSpan.FromSeconds(s))
            .Concat(new[] { TimeSpan.FromHours(20), TimeSpan.FromHours(-10), TimeSpan.FromSeconds(3), TimeSpan.FromHours(48), TimeSpan.FromSeconds(17) }))
        {
            // When the clock goes back, the run the search continues from is after now, and must not be used
            clock.Set(clock.GetUtcNow() + step);
            Assert.Equal(Make().GetNextRun(), job.GetNextRun());
        }
    }

    [Fact]
    public void IntervalWithALongPastStartAtIsFastAfterTheFirstSearch()
    {
        var clock = new ManualTime(Utc(2026, 12, 1));
        var job = Interval("* * * * * *", 2, Utc(2026, 12, 1) - TimeSpan.FromDays(30), clock);
        Assert.Equal(Utc(2026, 12, 1, 0, 0, 2), job.GetNextRun()); // walks 30 days of runs once

        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            job.GetNextRun();
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"1000 searches took {watch.Elapsed}");
    }

    // ------------------------------------------------------------ completed jobs are stopped (croner #485, #486)

    [Fact]
    public void JobIsStoppedWhenMaxRunsAreUsedUp()
    {
        var clock = new ManualTime(Utc(2025, 1, 1));
        int runs = 0;
        using var job = new CronJob("* * * * * *", _ => runs++, new CronJobOptions { TimeProvider = clock, MaxRuns = 2 });
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(job.IsStopped);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(job.IsStopped);
        Assert.False(job.IsScheduled);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task TheLastRunSeesTheJobStoppedButItsTokenIsNotCancelled()
    {
        var clock = new ManualTime(Utc(2025, 1, 1));
        var seen = new TaskCompletionSource<(bool Stopped, bool Cancelled)>();
        using var job = new CronJob("* * * * * *", (job, ct) =>
        {
            seen.SetResult((job.IsStopped, ct.IsCancellationRequested));
            return Task.CompletedTask;
        }, new CronJobOptions { TimeProvider = clock, MaxRuns = 1 });
        clock.Advance(TimeSpan.FromSeconds(1));
        var (stopped, cancelled) = await seen.Task;
        Assert.True(stopped);
        Assert.False(cancelled);
    }

    [Fact]
    public void OneOffJobIsStoppedAfterItRuns()
    {
        var clock = new ManualTime(Utc(2025, 1, 1));
        int runs = 0;
        using var job = new CronJob(Utc(2025, 1, 1, 0, 0, 10), _ => runs++, new CronJobOptions { TimeProvider = clock });
        Assert.False(job.IsStopped);
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(1, runs);
        Assert.True(job.IsStopped);
    }

    [Fact]
    public void OneOffJobInThePastIsStoppedOnCreation()
    {
        var clock = new ManualTime(Utc(2025, 1, 1));
        using var job = new CronJob(Utc(2024, 12, 31), _ => { }, new CronJobOptions { TimeProvider = clock });
        Assert.True(job.IsStopped);
    }

    [Fact]
    public void JobIsStoppedWhenStopAtPasses()
    {
        var clock = new ManualTime(Utc(2025, 1, 1));
        using var job = new CronJob("0 * * * * *", _ => { }, new CronJobOptions { TimeProvider = clock, StopAt = Utc(2025, 1, 1, 0, 1, 30) });
        Assert.False(job.IsStopped);
        // The run at 00:01:00 is the last one before stopAt
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.True(job.IsStopped);
    }

    [Fact]
    public void JobWithoutACallbackIsNotStopped()
    {
        var clock = new ManualTime(Utc(2025, 1, 1));
        var job = new CronJob(Utc(2024, 12, 31), new CronJobOptions { TimeProvider = clock });
        Assert.False(job.IsStopped);
        Assert.Null(job.GetNextRun());
        Assert.Single(job.GetPreviousRuns());
    }
}
