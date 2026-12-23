# Changelog

## 1.2.3 (2026-12-23)

Fixes `GetPreviousRuns()` with `StartAt` and `MinimumInterval` (croner for JavaScript 11.2.1-dev).

### Fixed

- With `MinimumInterval` and `StartAt`, `GetPreviousRuns()` counted the interval back from the given time and
  returned times the job never ran at: with runs at 01:00, 03:00, 05:00 and 07:00, it gave 06:00, 04:00 and 02:00
  from 08:30, and left out 07:00 from 07:30. It now returns the runs counted from `StartAt`, as `GetNextRun()` and
  the scheduler do (croner for JavaScript #550). Without `StartAt` nothing changes.

## 1.2.2 (2026-12-23)

Fixes `TriggerAsync()` with `MinimumInterval` (croner for JavaScript 11.2.1-dev.3).

### Fixed

- With `MinimumInterval`, a run started by `TriggerAsync()` did not delay the next scheduled run, so the two could
  be closer than the interval: with a 10 second interval and a `TriggerAsync()` 7 seconds after a run, the next run
  came 3 seconds later, while `GetNextRun()` said 10. Unlike croner for JavaScript, where only a run less than 30
  seconds away was affected, this held for any interval shorter than about 24.8 days: with a 60 second interval,
  the next run came 53 seconds after the manual one. The interval now counts from the manual run (croner #551).

## 1.2.1 (2026-12-22)

Fixes from croner for JavaScript 11.2.1-dev: `MinimumInterval` with and without `StartAt`, `GetNextRuns()` after a
pause, one-off times in the same second as `StartAt` or `StopAt`, and `Describe()` for steps that do not divide
their field.

### Fixed

- With `MinimumInterval` and `StartAt`, `GetNextRun()`, `GetNextRuns()` and `GetTimeToNextRun()` from a given time
  counted the interval from that time, and could give times the job never runs at: with runs at 01:00, 03:00 and
  05:00, `GetNextRun()` from 02:00 gave 04:00. They now count from the last run on the `StartAt` grid at or before
  that time, as the scheduler does, and give 03:00. Without `StartAt` nothing changes (croner #527, #534).
- With `MinimumInterval` and no `StartAt`, `GetNextRun()` and `GetTimeToNextRun()` without a time counted the
  interval from now instead of from the last run, so on a running job they gave a later time than the job runs at:
  with a 5 second interval and a run at 12:00:00, `GetNextRun()` at 12:00:02 gave 12:00:07 while the job ran at
  12:00:05, and `GetNextRuns()` gave 12:00:05. They now count from the last run, as the scheduler does. Once that run has passed, as when paused,
  they count from now (croner #542).
- `GetNextRuns()` without a time started from the last run instead of from now, so after a pause or a long run with
  `PreventOverlap` it listed times that had already passed: a job that runs every minute and last ran at 12:00 gave 12:01,
  12:02 and 12:03 at 12:30, while `GetNextRun()` gave 12:31. It now starts from now, like `GetNextRun()` (croner #543).
- A one-off time in the same second as a `StartAt` with a fraction of a second could be returned repeatedly by
  `GetNextRuns()`: with `StartAt` at 12:00:00.300, a job for 12:00:00.700 gave that time over and over.
  `GetNextRun()` and `GetTimeToNextRun()` now also return `null` for a time at or after it (croner #547).
- A one-off time later in the same second as `StopAt` still ran, although `StopAt` is exclusive: with `StopAt` at
  12:00:00.300, a job for 12:00:00.700 was returned by `GetNextRun()` and `GetPreviousRuns()` and ran. A one-off
  time is now compared with `StopAt` as given, as it already is with `StartAt` (croner #541).
- `Describe()` called a step that does not divide its field a constant interval: `*/21` minutes was "At every 21
  minutes." although the job runs at minutes 0, 21 and 42, so the gap from :42 to the next :00 is 18 minutes. Such
  steps for seconds, minutes, hours and months now list the values, "At minute 0, 21, and 42 past every hour." Year
  steps are unchanged (croner #529, as croner-rust).

## 1.2.0 (2026-12-17)

Fixes from croner for JavaScript 11.2.0. The year-step change below moves existing schedules.

### Changed

- **Behavior change:** a wildcard step in the year field counted from year 1, so `*/2` matched odd years. OCPS 1.2
  (section 4.4) requires wildcard year steps to expand from an even lower bound, so they now count from year 0: `*/2`
  is even years and `*/4` leap years, as in croner for JavaScript. A step larger than the year range throws instead of
  matching only year 1. To keep odd years, write a range such as `1971-5000/2` (#15).

### Fixed

- A job paused, or blocked by `PreventOverlap`, over a run could run off-pattern when the next run was more
  than about 24.8 days away: `0 0 0 1 * *` paused over 1 February ran on 25 February at 20:31. Timer waits are
  capped at `int.MaxValue` milliseconds, and the shortened timer compared against the skipped run. It now waits
  for the later of the next run and the run counted from the previous one (#11, croner #513). With
  `MinimumInterval` and no `StartAt`, a job waits for the run counted from the previous one while it is ahead, so
  capped waits no longer push it later (croner #510).
- `GetPreviousRuns()` listed the time of a one-off job before `StartAt`, although the job never runs and
  `GetNextRun()` returns `null` for it. Such a time is now left out (#12).
- `Swedish` wrote every step ordinal with ":e", so `0 */2 * * *` read "var 2:e timme". Ordinals ending in 1 or 2
  now take ":a" (2:a, 21:a, 22:a), except 11:e and 12:e (#13).

## 1.1.0 (2026-12-11)

Fixes and additions from croner for JavaScript 11.1.0 and its unreleased 11.2.0.

### Added

- `Cron.Validate(pattern, options)` checks a pattern without throwing, and returns a `CronValidation` with
  `IsValid` and, for an invalid pattern, the `Error`, `Message` and `Kind`, plus `Field` and `Value` when the
  error is about one field (as `Cron.validate()` in croner for JavaScript).
- `CronException.Field` (a new `CronField` enum) and `CronException.Value`: the field an error is about and the
  field as written, e.g. `CronField.Minute` and `"61"` for `61 * * * *`. The message names them too.
- `ICronLanguage.SerialConjunctionAnd`, with a default of `", " + ListConjunctionAnd`.

### Changed

- `DayOffset` moves each run in calendar days instead of 24-hour steps. A move across a DST change put the run
  an hour off: `0 0 * * *` in `Europe/Stockholm` with `DayOffset = -1` ran at 00:00 and 23:00 on 29 March 2025,
  and not on 30 March. The job now runs at the same wall clock time, `DayOffset` calendar days from the match,
  and the DST rules apply on the day it runs. One-off jobs move the same way, and `IsMatch` still tests the
  pattern itself.
- A started job that has no runs left (a one-off job that has run, `MaxRuns` used up, `StopAt` passed, or a
  one-off job created with a past time) is stopped: `IsStopped` is `true`, already during the last run. The
  token passed to that run is not cancelled.
- A day field whose first list item is `*` (or `?`) counts as unrestricted, as in OCPS 1.0 section 6.1:
  `0 12 *,1 * MON` runs on Mondays only, and `0 12 1 * *,MON` on the 1st only.

### Fixed

- `*` as a list item, as in `*,15`, threw `CronException`. It matches every value, as in croner for JavaScript.
- With `MinimumInterval` and a `StartAt` in the past, the next match was skipped when it was more than one
  interval after the last run but still ahead: `0 0 0 * * *` with a one-hour interval and `StartAt` at 21:58
  ran first at midnight a day later.
- With `MinimumInterval` and a `StartAt` in the future, the first run was at `StartAt` even when the pattern does
  not match it: `0 0 12 * * *` with a one-hour interval and `StartAt` at 10:30 ran at 10:30. Once `StartAt` had
  passed, the interval counted from `StartAt` instead of from the first match. The first run is now the first
  match from `StartAt` on, and the interval counts from there.
- With `MinimumInterval` and a `StartAt` in the past, every search without a reference walked all runs since
  `StartAt` again, so each run took longer the longer the job ran. The search now continues from the last run
  it found.
- `Describe()` read `0 0 1 * MON,FRI` as "on day 1 or Monday and Friday". Several days on either side now get
  a clause of their own: "on day 1, and on Monday and Friday". With AND, several weekdays read "(if it is also
  one of: Monday and Friday)".
- `Swedish` put a comma before "och" in lists of three or more ("tisdag, och fredag").

## 1.0.0 (2026-11-26)

The first stable release. The pattern syntax, DST rules and test cases match croner for JavaScript 11.0.1
(and its unreleased fixes) and croner-rust 5.0.1 (and its unreleased fixes). From this release on, the
public API follows semantic versioning.

### Breaking changes since 1.0.0-preview.2

- Stricter parsing, as in croner for JavaScript and croner-rust. Patterns that used to parse and run on an
  unintended schedule now throw `CronException`:
  - Weekday and month names have to stand alone: `SUN6` (read as 6), `JANFEB` (read as 12), `*/FRI`
    (read as `*/5`), `5#FRI`, `DEC1` and `MONTUE` are rejected. `MON-FRI/2`, `JAN,FEB`, `FRI#2`, `FRI#L`
    and `FRIL` work as before.
  - A number is digits only: `15W5` (read as `15W`), `LW5`, `5LL` and `5L#2` are rejected.
  - A list has no empty items: `15,,L`, `L,` and `,L` are rejected.
- `CronComponent.Min`, `Max` and `Step` are `int` instead of `ushort`, as is usual in .NET APIs.
- `CronPattern` equality includes the new `FixedTimeRule`.

### Added

- `CronParserOptions.FixedTimeRule` and `CronPattern.FixedTimeRule`: which patterns count as fixed-time jobs
  in DST handling. `SingleValue` (default) is unchanged; `NoWildcard` also counts lists and ranges without
  `*` or a step, closer to Vixie cron (as `fixedTimeRule: "no-wildcard"` in croner for JavaScript);
  `All` makes every pattern a fixed-time job, the behaviour of croner 2.x (as `FixedTimeRule::All` in
  croner-rust).
- `L` and `LW` can be combined in a day-of-month list: `L,LW` runs on the last day and the last weekday.
- `1-5L` (the last Monday to Friday of the month) is accepted, as in croner for JavaScript.
- `ICronLanguage.TheLastWorkingDayOfTheMonth`, with an English default and a Swedish translation.
- The test suite runs the OCPS 1.0 to 1.4 conformance test vectors. The README documents the conformance
  and the deliberate deviations, and compares Croner with Cronos, NCrontab and Quartz.NET.
- A BenchmarkDotNet project in `benchmarks/`.
- A package icon.

### Fixed

- Fixed-time jobs whose time falls in a DST gap longer than two hours, such as the day `Pacific/Apia`
  skipped on 2011-12-30, failed with `SearchLimitExceeded`. The end of a gap is now found by stepping out
  of it and bisecting back, for gaps of up to a week.
- Wall clock times are resolved through the zone's conversion from UTC only. `TimeZoneInfo.IsInvalidTime`
  and `IsAmbiguousTime` miss transitions that change the base offset, so in `Pacific/Apia` a search could
  return a time on the skipped day, which lies before its start.
- `SUN-SUN` is Sunday only; it was read as `0-7`, every day.
- With `QuartzWeekdays`, day-of-week ranges whose end is before their start wrap around the week, as in
  Quartz: `SAT-SUN`, `MON-SUN` and `FRI-MON` used to fail, and `FRI-TUE/2` is Friday, Sunday and Tuesday.
- `L,LW` matched only the last weekday: `LW` was stored as `L` plus a weekday flag.
- `Describe()` calls `LW` "the last weekday of the month" instead of "the last day of the month", and only
  calls a stepped field "every N" when it holds the values of `*/N`: `0-10/2 * * * *` was "At every 2
  minutes.", and `*/15,7` dropped the 7.
- `CronJob.GetPreviousRuns` from a reference with a fraction of a second includes the run earlier in the
  same second, as in croner for JavaScript 11.0.1. With `MinimumInterval`, runs are at least that long before
  the reference.

### Performance

- A search in a time zone is about 4x faster: `TimeZoneInfo.GetAdjustmentRules()`, which copies every rule,
  was called on each search.
- Parsing is about 7x faster (`*/5 * * * *`: from about 21 µs to 3 µs): a `*` field, such as the default
  year field with its 5,000 values, is filled in one pass.

## 1.0.0-preview.2

Second preview of the first release. Shares its pattern syntax, DST rules and test cases with the other Croner implementations.

- `Cron`: parse OCPS-compliant patterns (5-7 fields, `L`, `W`, `LW`, `#`, `?`, `+`, nicknames), match times,
  get next/previous occurrences and enumerate them in any `TimeZoneInfo` with well-defined DST rules.
  Implements `IParsable<Cron>`.
- `Cron.Describe()`: plain-language descriptions in English and Swedish, extensible through `ICronLanguage`.
- `CronJob`: schedule sync or async callbacks with cancellation, pause/resume/stop, `StopAsync`/`DisposeAsync` that
  wait for running callbacks, max runs, minimum interval, overlap prevention, error handling, start/stop dates,
  day offsets, one-off times and `TimeProvider` support.
- No dependencies. Targets .NET 8 and .NET 10. Trimming- and AOT-compatible.

### Changes since 1.0.0-preview.1

The API was reworked to follow .NET conventions. Renamed members:

| 1.0.0-preview.1 | 1.0.0-preview.2 |
| --- | --- |
| `Cron.FindNextOccurrence` / `FindPreviousOccurrence` | `GetNextOccurrence` / `GetPreviousOccurrence` |
| `Cron.TryFindOccurrence(start, zone, inclusive, direction, out)` | `TryGetNextOccurrence` / `TryGetPreviousOccurrence` |
| `Cron.IterAfter` / `IterBefore` / `IterFrom` | `GetNextOccurrences` / `GetPreviousOccurrences` (with `inclusive`), new `GetOccurrences(from, to)` |
| `Cron.IsTimeMatching`, `CronJob.Match` | `IsMatch` |
| `Cron.YearUpperLimit` / `YearLowerLimit` | `Cron.MaxYear` / `Cron.MinYear` |
| `CronPattern.Pattern` | `CronPattern.Expression` |
| `CronPattern.Days`, `IsDomWildcard`, `IsDowWildcard`, `MatchesDomAndDow` | `DaysOfMonth`, `IsDayOfMonthWildcard`, `IsDayOfWeekWildcard`, `RequiresBothDayFields` |
| `CronComponent.Values()` | `GetValues()` |
| `ICronLanguage.EverySecondPhrase` / `DomAndDowIfAlso` / `DomAndDowIfAlsoOneOf` | `EverySecond` / `IfAlsoDayOfWeek` / `IfAlsoOneOfDaysOfWeek` |
| `CronParserOptions.DomAndDow` / `AlternativeWeekdays` / `SloppyRanges` | `RequireBothDayFields` / `QuartzWeekdays` / `LenientSteps` |
| `CronErrorKind.TimeSearchLimitExceeded` / `ComponentError` / `IllegalCharacters` | `SearchLimitExceeded` / `InvalidField` / `IllegalCharacter` |
| `CronJob.NextRun` / `NextRuns(n)` / `Enumerate` / `PreviousRuns(n)` / `TimeToNext` | `GetNextRun` / `GetNextRuns().Take(n)` / `GetNextRuns` / `GetPreviousRuns().Take(n)` / `GetTimeToNextRun` |
| `CronJob.IsRunning` / `IsBusy` / `RunsLeft` / `Once` | `IsScheduled` / `IsExecuting` / `RemainingRuns` / `RunOnceAt` |
| `CronJob.Schedule(callback)` / `Trigger()` | `Start(callback)` / `TriggerAsync(cancellationToken)` |
| `CronJobOptions.Interval` / `Paused` / `Protect` / `OnBlocked` / `AllowPast` | `MinimumInterval` / `StartPaused` / `PreventOverlap` / `OnSkipped` / `RunIfPast` |
| `CronJobOptions.Mode`, `DomAndDow`, `AlternativeWeekdays`, `SloppyRanges` | `CronJobOptions.Parser` (a `CronParserOptions`) |

Removed:

- `CronJobOptions.Catch`: set `OnError`, for example to `(_, _) => { }`.
- `CronJob.ScheduledJobs` and unique job names: keep references to your jobs, for example in DI. `Name` remains, for logging.
- `CronJob.Pattern`: use `job.Cron`.
- One-off jobs from ISO 8601 strings: pass a `DateTimeOffset`.
- `CronParser`, `Describer` and `Direction` are no longer public: use `Cron.Parse` and `Cron.Describe`.

Added:

- Async callbacks can take a `CancellationToken`, cancelled when the job is stopped or disposed.
- `CronJob.StopAsync()` and `IAsyncDisposable`: stop and wait for running callbacks.
- `CronJob.IsPaused`, `CronJob.ToString()`.
- `Cron` implements `IParsable<Cron>`.
- `Cron.GetOccurrences(from, to)` for a range.

Fixed:

- Month names are only accepted in the month field, and weekday names in the day-of-week field;
  `0 0 * MON *` used to be read as January.
- `L` alone in the day-of-week field is rejected; it never matched.
- `IsExecuting` stays `true` until all overlapping runs have finished.
- `Cron.TryParse` returns `false` for a `null` pattern instead of throwing, and is annotated for nullable analysis.
- Patterns parsed with different weekday numbering or step options compare equal when their fields are equal.
- `ICronLanguage.DayOfWeekNames` and `MonthNames` are `IReadOnlyList<string>`, so the built-in languages cannot be changed by accident.
- The default time zone of a `CronJob` comes from its `TimeProvider`.
- Clearer `CronException` messages.
- Source Link, deterministic CI builds and package validation.
