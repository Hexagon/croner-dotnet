using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace Croner;

/// <summary>
/// A scheduled job: runs a callback on a cron pattern (or once, at a given time), and answers
/// questions about its schedule.
/// </summary>
/// <remarks>
/// Members are thread-safe. Dispose the job, or call <see cref="Stop"/> or <see cref="StopAsync"/>,
/// to stop its timer.
/// </remarks>
/// <example>
/// <code>
/// using var job = new CronJob("*/5 * * * * *", _ => Console.WriteLine("Every 5 seconds"));
///
/// // Only evaluate, never run:
/// DateTimeOffset? next = new CronJob("0 0 * * FRI").GetNextRun();
/// </code>
/// </example>
public sealed class CronJob : IDisposable, IAsyncDisposable
{
    // Longest single timer wait; longer waits are re-checked when it fires.
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMilliseconds(int.MaxValue);

    private readonly object _lock = new();
    private readonly Zone _zone;
    private readonly TimeProvider _time;
    private readonly DateTimeOffset? _startAt;
    private readonly DateTimeOffset? _stopAt;
    private readonly TimeSpan _startAtRounding;
    // How far StopAt was moved up to a whole second.
    private readonly TimeSpan _stopAtRounding;
    private readonly DateTimeOffset? _once;
    // When the one-off job runs: _once, moved DayOffset calendar days.
    private readonly DateTimeOffset? _onceRun;
    // Not disposed: callbacks that are still running hold its token after Stop(), and a source without a timer or
    // linked tokens holds no resources.
    private readonly CancellationTokenSource _stopping = new();
    private readonly HashSet<Task> _inFlight = new();

    private Func<CronJob, CancellationToken, Task>? _callback;
    private ITimer? _timer;
    private bool _kill;
    private bool _paused;
    private int _executing;
    private int? _maxRuns;
    private DateTimeOffset? _currentRun;
    private DateTimeOffset? _previousRun;
    // With MinimumInterval and StartAt: the last run CalculatePreviousRun found, so it continues from there.
    private DateTimeOffset? _lastIntervalRun;

    /// <summary>
    /// Creates a job that only evaluates its schedule. Call <see cref="Start(Action{CronJob})"/> to run a callback.
    /// </summary>
    /// <param name="pattern">A cron pattern.</param>
    /// <param name="options">Options.</param>
    /// <exception cref="CronException">The pattern is invalid.</exception>
    public CronJob(string pattern, CronJobOptions? options = null)
        : this(ParsePattern(pattern, options), null, null, options)
    {
    }

    /// <summary>Creates and starts a job.</summary>
    /// <param name="pattern">A cron pattern.</param>
    /// <param name="callback">Runs on every match.</param>
    /// <param name="options">Options.</param>
    /// <exception cref="CronException">The pattern is invalid.</exception>
    public CronJob(string pattern, Action<CronJob> callback, CronJobOptions? options = null)
        : this(ParsePattern(pattern, options), null, Wrap(callback), options)
    {
    }

    /// <summary>Creates and starts a job with an asynchronous callback.</summary>
    /// <param name="pattern">A cron pattern.</param>
    /// <param name="callback">Runs on every match. Overlap prevention waits for the returned task.</param>
    /// <param name="options">Options.</param>
    /// <exception cref="CronException">The pattern is invalid.</exception>
    public CronJob(string pattern, Func<CronJob, Task> callback, CronJobOptions? options = null)
        : this(ParsePattern(pattern, options), null, Wrap(callback), options)
    {
    }

    /// <summary>Creates and starts a job with an asynchronous, cancellable callback.</summary>
    /// <param name="pattern">A cron pattern.</param>
    /// <param name="callback">
    /// Runs on every match. The token is cancelled when the job is stopped or disposed.
    /// Overlap prevention waits for the returned task.
    /// </param>
    /// <param name="options">Options.</param>
    /// <exception cref="CronException">The pattern is invalid.</exception>
    public CronJob(string pattern, Func<CronJob, CancellationToken, Task> callback, CronJobOptions? options = null)
        : this(ParsePattern(pattern, options), null, callback ?? throw new ArgumentNullException(nameof(callback)), options)
    {
    }

    /// <summary>Creates a one-off job that only evaluates its schedule.</summary>
    /// <param name="runAt">When the job runs.</param>
    /// <param name="options">Options.</param>
    public CronJob(DateTimeOffset runAt, CronJobOptions? options = null)
        : this(null, runAt, null, options)
    {
    }

    /// <summary>Creates and starts a job that runs once, at <paramref name="runAt"/>.</summary>
    public CronJob(DateTimeOffset runAt, Action<CronJob> callback, CronJobOptions? options = null)
        : this(null, runAt, Wrap(callback), options)
    {
    }

    /// <summary>Creates and starts an asynchronous job that runs once, at <paramref name="runAt"/>.</summary>
    public CronJob(DateTimeOffset runAt, Func<CronJob, Task> callback, CronJobOptions? options = null)
        : this(null, runAt, Wrap(callback), options)
    {
    }

    /// <summary>Creates and starts an asynchronous, cancellable job that runs once, at <paramref name="runAt"/>.</summary>
    public CronJob(DateTimeOffset runAt, Func<CronJob, CancellationToken, Task> callback, CronJobOptions? options = null)
        : this(null, runAt, callback ?? throw new ArgumentNullException(nameof(callback)), options)
    {
    }

    private CronJob(Cron? cron, DateTimeOffset? runAt, Func<CronJob, CancellationToken, Task>? callback, CronJobOptions? options)
    {
        Options = options ?? new CronJobOptions();
        _time = Options.TimeProvider ?? TimeProvider.System;

        if (Options.TimeZone is not null && Options.UtcOffset is not null)
        {
            throw new ArgumentException("Combining 'UtcOffset' with 'TimeZone' is not allowed.", nameof(options));
        }
        if (Options.UtcOffset is TimeSpan offset && (offset < TimeSpan.FromMinutes(-870) || offset > TimeSpan.FromMinutes(870)))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "UtcOffset must be between -14:30 and +14:30.");
        }
        if (Options.MinimumInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MinimumInterval can not be negative.");
        }
        if (Options.MaxRuns is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxRuns can not be negative.");
        }

        _zone = Options.TimeZone is not null ? Zone.Of(Options.TimeZone)
            : Options.UtcOffset is TimeSpan fixedOffset ? Zone.Fixed(fixedOffset)
            : Zone.Of(_time.LocalTimeZone);

        if (Options.StartAt is DateTimeOffset startAt)
        {
            // Read startAt as a whole second, rounding up.
            _startAt = RoundUpToSecond(startAt);
            _startAtRounding = _startAt.Value - startAt;
        }
        if (Options.StopAt is DateTimeOffset stopAt)
        {
            _stopAt = RoundUpToSecond(stopAt);
            _stopAtRounding = _stopAt.Value - stopAt;
        }

        _maxRuns = Options.MaxRuns;
        _paused = Options.StartPaused;
        Cron = cron;
        _once = runAt is DateTimeOffset once ? _zone.ToZone(once) : null;
        // A one-off job runs at the same wall clock time DayOffset calendar days later.
        _onceRun = _once is DateTimeOffset o ? _zone.ToZone(Croner.Cron.ShiftOnce(o, Options.DayOffset, _zone)) : null;

        if (callback is not null)
        {
            _callback = callback;
            ScheduleNext(null);
        }
    }

    /// <summary>The job's name, from <see cref="CronJobOptions.Name"/>.</summary>
    public string? Name => Options.Name;

    /// <summary>The options the job was created with.</summary>
    public CronJobOptions Options { get; }

    /// <summary>The parsed schedule, or <c>null</c> for a one-off job.</summary>
    public Cron? Cron { get; }

    /// <summary>
    /// The time a one-off job was created with, or <c>null</c> for a cron job. With <see cref="CronJobOptions.DayOffset"/>
    /// it runs at the same wall clock time that many calendar days later.
    /// </summary>
    public DateTimeOffset? RunOnceAt => _once;

    /// <summary>The value of <see cref="CronJobOptions.Context"/>.</summary>
    public object? Context => Options.Context;

    /// <summary>Whether the job has a callback, is not paused or stopped, and has a future run.</summary>
    public bool IsScheduled
    {
        get
        {
            lock (_lock)
            {
                return !_paused && !_kill && _callback is not null && NextTarget(_currentRun, Now()) is not null;
            }
        }
    }

    /// <summary>Whether the job is paused.</summary>
    public bool IsPaused
    {
        get
        {
            lock (_lock)
            {
                return _paused;
            }
        }
    }

    /// <summary>Whether the job has been stopped for good.</summary>
    public bool IsStopped
    {
        get
        {
            lock (_lock)
            {
                return _kill;
            }
        }
    }

    /// <summary>Whether the callback is executing right now.</summary>
    public bool IsExecuting
    {
        get
        {
            lock (_lock)
            {
                return _executing > 0;
            }
        }
    }

    /// <summary>The start time of the current run, or of the latest if none is in progress.</summary>
    public DateTimeOffset? CurrentRun
    {
        get
        {
            lock (_lock)
            {
                return _currentRun;
            }
        }
    }

    /// <summary>The start time of the latest completed run.</summary>
    public DateTimeOffset? PreviousRun
    {
        get
        {
            lock (_lock)
            {
                return _previousRun;
            }
        }
    }

    /// <summary>Remaining scheduled runs with <see cref="CronJobOptions.MaxRuns"/>, otherwise <c>null</c>.</summary>
    public int? RemainingRuns
    {
        get
        {
            lock (_lock)
            {
                return _maxRuns;
            }
        }
    }

    /// <summary>Gets the next run after <paramref name="from"/> (default: now), or <c>null</c> if there is none.</summary>
    public DateTimeOffset? GetNextRun(DateTimeOffset? from = null)
    {
        lock (_lock)
        {
            return NextTarget(from, Now(), from is not null);
        }
    }

    /// <summary>
    /// Lazily enumerates the runs after <paramref name="from"/> (default: now, as <see cref="GetNextRun"/>), respecting
    /// <see cref="CronJobOptions.MaxRuns"/>, <see cref="CronJobOptions.StopAt"/> and the other options.
    /// </summary>
    public IEnumerable<DateTimeOffset> GetNextRuns(DateTimeOffset? from = null)
    {
        int remaining;
        DateTimeOffset now;
        DateTimeOffset? cursor;
        lock (_lock)
        {
            remaining = _maxRuns ?? int.MaxValue;
            now = Now();
            // Without a time, start from now like GetNextRun(), which counts the interval from the last run
            cursor = from;
        }
        bool fromStart = from is not null;
        while (remaining-- > 0)
        {
            DateTimeOffset? next;
            lock (_lock)
            {
                next = NextTarget(cursor, now, fromStart);
            }
            if (next is null)
            {
                yield break;
            }
            yield return next.Value;
            cursor = next;
            // Only the given start time is a start time, the runs after it are previous runs
            fromStart = false;
        }
    }

    /// <summary>
    /// Lazily enumerates the runs before <paramref name="before"/> (default: now), most recent first,
    /// respecting <see cref="CronJobOptions.StartAt"/> and the other options. With
    /// <see cref="CronJobOptions.MinimumInterval"/> and <see cref="CronJobOptions.StartAt"/>, the runs are counted
    /// from StartAt, as the scheduler does.
    /// </summary>
    public IEnumerable<DateTimeOffset> GetPreviousRuns(DateTimeOffset? before = null)
    {
        DateTimeOffset now;
        lock (_lock)
        {
            now = Now();
        }
        if (_startAt is DateTimeOffset startAt && Options.MinimumInterval > TimeSpan.Zero && _onceRun is null)
        {
            foreach (DateTimeOffset run in PreviousIntervalRuns(before ?? now, startAt))
            {
                yield return run;
            }
            yield break;
        }
        DateTimeOffset? cursor = before;
        while (true)
        {
            DateTimeOffset? previous;
            lock (_lock)
            {
                previous = PreviousTarget(cursor, now);
            }
            if (previous is null)
            {
                yield break;
            }
            yield return previous.Value;
            cursor = previous;
        }
    }

    /// <summary>Time from <paramref name="from"/> (default now) to the next run, or <c>null</c> if there is none.</summary>
    public TimeSpan? GetTimeToNextRun(DateTimeOffset? from = null)
    {
        lock (_lock)
        {
            DateTimeOffset now = Now();
            return NextTarget(from, now, from is not null) is DateTimeOffset next ? next - (from ?? now) : null;
        }
    }

    /// <summary>Checks whether <paramref name="time"/> (to the second) matches the schedule.</summary>
    public bool IsMatch(DateTimeOffset time)
    {
        if (_once is DateTimeOffset once)
        {
            return TruncateToSecond(time) == TruncateToSecond(once);
        }
        return Cron!.IsMatch(_zone.ToZone(time));
    }

    /// <summary>Pauses the job. Returns <c>false</c> if it was stopped.</summary>
    public bool Pause()
    {
        lock (_lock)
        {
            _paused = true;
            return !_kill;
        }
    }

    /// <summary>Resumes a paused job. Returns <c>false</c> if it was stopped.</summary>
    public bool Resume()
    {
        lock (_lock)
        {
            _paused = false;
            return !_kill;
        }
    }

    /// <summary>Starts a job created without a callback.</summary>
    /// <exception cref="InvalidOperationException">The job already has a callback.</exception>
    public CronJob Start(Action<CronJob> callback) => Start(Wrap(callback));

    /// <summary>Starts a job created without a callback, with an asynchronous callback.</summary>
    /// <exception cref="InvalidOperationException">The job already has a callback.</exception>
    public CronJob Start(Func<CronJob, Task> callback) => Start(Wrap(callback));

    /// <summary>
    /// Starts a job created without a callback, with an asynchronous callback whose token is cancelled when the job stops.
    /// </summary>
    /// <exception cref="InvalidOperationException">The job already has a callback.</exception>
    public CronJob Start(Func<CronJob, CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (_lock)
        {
            if (_callback is not null)
            {
                throw new InvalidOperationException("The job already has a callback.");
            }
            _callback = callback;
        }
        ScheduleNext(null);
        return this;
    }

    /// <summary>
    /// Runs the callback now, outside the schedule. Does not count against <see cref="CronJobOptions.MaxRuns"/>.
    /// Exceptions from the callback go to <see cref="CronJobOptions.OnError"/> when it is set, and otherwise
    /// to the returned task.
    /// </summary>
    /// <param name="cancellationToken">Cancels the token passed to the callback, together with stopping the job.</param>
    public Task TriggerAsync(CancellationToken cancellationToken = default)
    {
        Task run = TrackRun(Now(), cancellationToken);
        // The interval counts from this run too, so move a waiting run that would come too early (croner #551)
        bool reschedule;
        lock (_lock)
        {
            reschedule = Options.MinimumInterval > TimeSpan.Zero && _timer is not null;
        }
        if (reschedule)
        {
            ScheduleNext(null);
        }
        return run;
    }

    /// <summary>
    /// Stops the job for good. Running callbacks see their cancellation token cancelled, but are not waited for;
    /// use <see cref="StopAsync"/> to wait.
    /// </summary>
    public void Stop()
    {
        lock (_lock)
        {
            _kill = true;
            _timer?.Dispose();
            _timer = null;
        }
        if (!_stopping.IsCancellationRequested)
        {
            _stopping.Cancel();
        }
    }

    /// <summary>Stops the job for good, and waits until running callbacks have finished.</summary>
    /// <param name="cancellationToken">Stops waiting; the job is stopped either way.</param>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Stop();
        Task[] running;
        lock (_lock)
        {
            running = _inFlight.ToArray();
        }
        try
        {
            await Task.WhenAll(running).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A failed run has already been reported, to OnError, the thread pool or TriggerAsync's caller.
        }
    }

    /// <summary>Stops the job. See <see cref="Stop"/>.</summary>
    public void Dispose() => Stop();

    /// <summary>Stops the job and waits for running callbacks. See <see cref="StopAsync"/>.</summary>
    public ValueTask DisposeAsync() => new(StopAsync());

    /// <inheritdoc />
    public override string ToString() =>
        (Name is null ? "" : Name + ": ") + (Cron?.ToString() ?? _once?.ToString("O", System.Globalization.CultureInfo.InvariantCulture));

    // ------------------------------------------------------------------
    // Scheduling
    // ------------------------------------------------------------------

    private static Cron ParsePattern(string pattern, CronJobOptions? options)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        return Cron.Parse(pattern, options?.Parser);
    }

    private static Func<CronJob, CancellationToken, Task> Wrap(Action<CronJob> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return (job, _) =>
        {
            callback(job);
            return Task.CompletedTask;
        };
    }

    private static Func<CronJob, CancellationToken, Task> Wrap(Func<CronJob, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return (job, _) => callback(job);
    }

    private DateTimeOffset Now() => _zone.ToZone(_time.GetUtcNow());

    private bool PreventOverlap => Options.PreventOverlap || Options.OnSkipped is not null;

    /// <param name="nowOverride">The time to schedule from, instead of the clock.</param>
    /// <param name="pending">The time the previous timer waited for, when it fired without running the job.</param>
    private void ScheduleNext(DateTimeOffset? nowOverride, DateTimeOffset? pending = null)
    {
        lock (_lock)
        {
            if (_kill || _callback is null)
            {
                return;
            }

            DateTimeOffset now = nowOverride ?? Now();
            if (NextTarget(null, now) is not DateTimeOffset next)
            {
                Complete();
                return;
            }
            TimeSpan wait = next - now;

            // If the clock stepped backward past the current run, search from now so that target and wait agree.
            DateTimeOffset? previous = _currentRun;
            if (previous > now)
            {
                previous = null;
            }
            if (NextTarget(previous, now) is not DateTimeOffset target)
            {
                Complete();
                return;
            }

            // After a skipped run (paused or blocked), keep waiting for its replacement across capped waits.
            // Counting the interval again from each wakeup would keep pushing it into the future.
            if (target <= now && pending > now)
            {
                target = pending.Value;
            }

            // Without StartAt, a run counted from the previous one is the next run while it is ahead. Counting from
            // now instead would move it later on every capped wait (croner for JavaScript #510).
            if (Options.StartAt is null && target > now)
            {
                next = target;
                wait = next - now;
            }

            // A wait longer than MaxDelay is cut short, and the timer then fires before the next run. It must not run
            // the job for a target that has already passed (a run skipped while paused), so it checks against the
            // later of the next run and the run counted from the previous one.
            DateTimeOffset deadline = target > next ? target : next;

            if (wait > MaxDelay)
            {
                wait = MaxDelay;
            }
            if (wait < TimeSpan.Zero)
            {
                wait = _paused ? TimeSpan.FromSeconds(1) : TimeSpan.Zero;
            }

            _timer?.Dispose();
            _timer = _time.CreateTimer(_ => CheckTrigger(deadline), null, wait, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Marks a job that has no runs left (a one-off job that has run, <see cref="CronJobOptions.MaxRuns"/> used up,
    /// <see cref="CronJobOptions.StopAt"/> passed) as stopped. Unlike <see cref="Stop"/>, the token of a run that is
    /// still going, such as the last one, is not cancelled. Call with <c>_lock</c> held.
    /// </summary>
    private void Complete()
    {
        _kill = true;
        _timer?.Dispose();
        _timer = null;
    }

    private void CheckTrigger(DateTimeOffset target)
    {
        DateTimeOffset now = Now();
        bool shouldRun, isBlocked;
        lock (_lock)
        {
            if (_kill)
            {
                return;
            }
            shouldRun = !_paused && now >= target;
            isBlocked = _executing > 0 && PreventOverlap;
            if (shouldRun && !isBlocked && _maxRuns is not null)
            {
                _maxRuns--;
                if (_maxRuns == 0)
                {
                    // The last run sees the job stopped.
                    Complete();
                }
            }
        }

        if (shouldRun && !isBlocked)
        {
            _ = RunScheduled(now);
        }
        else if (shouldRun && isBlocked && Options.OnSkipped is Action<CronJob> onSkipped)
        {
            ThreadPool.QueueUserWorkItem(_ => onSkipped(this));
        }

        ScheduleNext(shouldRun ? null : now, target);
    }

    private async Task RunScheduled(DateTimeOffset initiation)
    {
        try
        {
            await TrackRun(initiation, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Not handled by OnError: surface it like an unhandled exception in a timer callback.
            ExceptionDispatchInfo info = ExceptionDispatchInfo.Capture(ex);
            ThreadPool.QueueUserWorkItem(_ => info.Throw());
        }
    }

    private Task TrackRun(DateTimeOffset initiation, CancellationToken cancellationToken)
    {
        Task run = Run(initiation, cancellationToken);
        lock (_lock)
        {
            _inFlight.Add(run);
        }
        run.ContinueWith(
            completed =>
            {
                lock (_lock)
                {
                    _inFlight.Remove(completed);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return run;
    }

    private async Task Run(DateTimeOffset initiation, CancellationToken cancellationToken)
    {
        Func<CronJob, CancellationToken, Task>? callback;
        lock (_lock)
        {
            _executing++;
            _currentRun = initiation;
            callback = _callback;
        }

        using CancellationTokenSource? linked = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, cancellationToken)
            : null;
        CancellationToken token = linked?.Token ?? _stopping.Token;

        try
        {
            if (callback is not null)
            {
                try
                {
                    await callback(this, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
                {
                    // The job was stopped while the callback ran.
                }
                catch (Exception ex) when (Options.OnError is not null)
                {
                    try
                    {
                        Options.OnError(ex, this);
                    }
                    catch
                    {
                        // Errors thrown by the error handler must not disrupt the job.
                    }
                }
            }
        }
        finally
        {
            lock (_lock)
            {
                _previousRun = initiation;
                _executing--;
            }
        }
    }

    // ------------------------------------------------------------------
    // Schedule calculations (call with _lock held)
    // ------------------------------------------------------------------

    /// <summary>
    /// The next run after <paramref name="reference"/> (default now). The reference, startAt and stopAt are all
    /// compared with the actual run time, <see cref="CronJobOptions.DayOffset"/> included. <paramref name="fromStart"/>
    /// says that <paramref name="reference"/> is a start time given by the caller, not a previous run.
    /// </summary>
    private DateTimeOffset? NextTarget(DateTimeOffset? reference, DateTimeOffset now, bool fromStart = false) =>
        Next(reference is DateTimeOffset r ? _zone.ToZone(r) : null, now, _startAt, _stopAt, fromStart);

    private DateTimeOffset? PreviousTarget(DateTimeOffset? reference, DateTimeOffset now) =>
        Previous(_zone.ToZone(reference ?? now), _startAt, _stopAt);

    private DateTimeOffset? Next(DateTimeOffset? previousRun, DateTimeOffset now, DateTimeOffset? startAt, DateTimeOffset? stopAt, bool fromStart)
    {
        bool isEnumerating = previousRun is not null;
        bool hasPreviousRun = previousRun is not null || _currentRun is not null;

        // With startAt and an interval but no previous run, work out when the last run should have been. With
        // startAt in the future there is none, and the first run is the first match from startAt on.
        if (previousRun is null && startAt is not null && Options.MinimumInterval > TimeSpan.Zero)
        {
            previousRun = CalculatePreviousRun(startAt.Value, now);
            hasPreviousRun = previousRun is not null;
        }
        else if (fromStart && previousRun is DateTimeOffset start && startAt is not null
            && Options.MinimumInterval > TimeSpan.Zero && _onceRun is null)
        {
            // A start time is not a run: with startAt, the runs sit on the grid counted from startAt, so count the
            // interval from the last of them at or before the start time, as the scheduler does (croner #534).
            if (start >= startAt)
            {
                if (CalculatePreviousRun(startAt.Value, start) is DateTimeOffset lastRun)
                {
                    previousRun = lastRun;
                    hasPreviousRun = true;
                }
                else
                {
                    // The first run is still ahead, so the interval does not delay it
                    hasPreviousRun = false;
                }
            }
        }
        else if (previousRun is null && Options.MinimumInterval > TimeSpan.Zero && _currentRun is DateTimeOffset lastRun
            && _onceRun is null)
        {
            // Without a start time, the interval counts from the last run, as the scheduler does. If the run after it
            // has passed, as when paused, the scheduler counts from now instead (croner #542).
            if (lastRun <= now && FindNext(lastRun, true) is DateTimeOffset fromLastRun && fromLastRun > now)
            {
                previousRun = lastRun;
            }
        }

        DateTimeOffset reference = previousRun ?? now;

        // The search never starts before startAt, and a run before startAt does not count, so the interval does
        // not delay the first run. Only pattern searches need the rounded startAt: a one-off time can be earlier in
        // that same second, so moving the reference back would return it again.
        if (startAt is not null && _onceRun is null && reference < startAt)
        {
            reference = startAt.Value.AddSeconds(-1);
            hasPreviousRun = false;
        }

        DateTimeOffset? nextRun;
        if (_onceRun is DateTimeOffset once)
        {
            nextRun = once;
            long past = (reference - once).Ticks;
            if (IsBeforeStartAt(once, startAt)
                || IsAtOrAfterStopAt(once, stopAt)
                || (_currentRun is not null && once <= _currentRun)
                || (isEnumerating ? past >= 0 : past > TimeSpan.TicksPerSecond && !Options.RunIfPast))
            {
                return null;
            }
        }
        else
        {
            nextRun = FindNext(reference, hasPreviousRun);
        }

        if (nextRun is null || _maxRuns is <= 0 || _kill || (stopAt is not null && nextRun >= stopAt))
        {
            return null;
        }
        return nextRun;
    }

    /// <summary>
    /// Whether a one-off time is before <paramref name="startAt"/>. A one-off time is an exact instant, so it is
    /// compared with StartAt as given, before rounding to whole seconds.
    /// </summary>
    private bool IsBeforeStartAt(DateTimeOffset once, DateTimeOffset? startAt) =>
        startAt is not null && once < startAt - _startAtRounding;

    /// <summary>
    /// Whether a one-off time is at or after <paramref name="stopAt"/>, compared with StopAt as given, before
    /// rounding to whole seconds.
    /// </summary>
    private bool IsAtOrAfterStopAt(DateTimeOffset once, DateTimeOffset? stopAt) =>
        stopAt is not null && once >= stopAt - _stopAtRounding;

    private DateTimeOffset? Previous(DateTimeOffset reference, DateTimeOffset? startAt, DateTimeOffset? stopAt)
    {
        if (stopAt is not null && reference > stopAt)
        {
            reference = stopAt.Value;
        }

        // A one-off time before StartAt never runs, see Next
        if (_onceRun is DateTimeOffset once)
        {
            return !IsBeforeStartAt(once, startAt) && !IsAtOrAfterStopAt(once, stopAt) && once < reference ? once : null;
        }

        DateTimeOffset? previous;
        try
        {
            // A run counts when it lies at least the minimum interval before the reference, so a run earlier in
            // the same second as a reference with a fraction of a second counts, unless there is an interval.
            DateTimeOffset latest = reference - Options.MinimumInterval;
            bool inclusive = Options.MinimumInterval > TimeSpan.Zero || latest.Ticks % TimeSpan.TicksPerSecond != 0;
            previous = Cron!.FindOccurrence(inclusive ? TruncateToSecond(latest) : latest, _zone, inclusive, Direction.Backward, Options.DayOffset);
        }
        catch (CronException)
        {
            return null;
        }

        return startAt is not null && previous < startAt ? null : previous;
    }

    /// <summary>The first match after <paramref name="reference"/>, at least one interval after a previous run.</summary>
    private DateTimeOffset? FindNext(DateTimeOffset reference, bool hasPreviousRun)
    {
        try
        {
            return hasPreviousRun && Options.MinimumInterval > TimeSpan.FromSeconds(1)
                ? Cron!.FindOccurrence(TruncateToSecond(reference) + Options.MinimumInterval, _zone, true, Direction.Forward, Options.DayOffset)
                : Cron!.FindOccurrence(reference, _zone, false, Direction.Forward, Options.DayOffset);
        }
        catch (CronException)
        {
            return null;
        }
    }

    /// <summary>
    /// With startAt and an interval and no previous run: the last run there would have been between startAt and now,
    /// or <c>null</c> when the first run, the first match from startAt on, is still ahead.
    /// </summary>
    /// <remarks>
    /// The runs since startAt are the same on every call, so the walk continues from the last run it found instead
    /// of walking all of them again. It starts over when that run is after now, as when the clock went back or
    /// an enumeration searches from an earlier time.
    /// </remarks>
    private DateTimeOffset? CalculatePreviousRun(DateTimeOffset startAt, DateTimeOffset now)
    {
        if (startAt > now)
        {
            return null;
        }

        DateTimeOffset previous;
        if (_lastIntervalRun is DateTimeOffset found && found <= now)
        {
            previous = found;
        }
        else
        {
            // startAt is not a run unless the pattern matches it, so start from the first match.
            if (FindNext(startAt.AddSeconds(-1), false) is not DateTimeOffset first || first > now)
            {
                return null;
            }
            previous = first;
        }

        while (previous + Options.MinimumInterval <= now)
        {
            // A run after now has not happened yet; it is the next run.
            if (FindNext(previous, true) is not DateTimeOffset next || next > now)
            {
                break;
            }
            previous = next;
        }
        _lastIntervalRun = previous;
        return previous;
    }

    /// <summary>
    /// The runs before <paramref name="end"/> with StartAt and MinimumInterval, most recent first. Which times those
    /// are depends on the runs before them, so they are walked forward from StartAt, as the scheduler does, rather
    /// than back from <paramref name="end"/> (croner #550). They are found in batches that double in size, each
    /// ending at the earliest run of the batch before.
    /// </summary>
    private IEnumerable<DateTimeOffset> PreviousIntervalRuns(DateTimeOffset end, DateTimeOffset startAt)
    {
        int count = 16;
        while (true)
        {
            List<DateTimeOffset> batch;
            bool all;
            lock (_lock)
            {
                (batch, all) = IntervalRunsBefore(end, startAt, count);
            }
            for (int i = batch.Count - 1; i >= 0; i--)
            {
                yield return batch[i];
            }
            if (all)
            {
                yield break;
            }
            end = batch[0];
            count = Math.Min(count * 2, 1 << 20);
        }
    }

    /// <summary>
    /// The last <paramref name="count"/> runs before <paramref name="end"/>, oldest first, and whether they are all
    /// the runs before it. The walk starts from the last run at or before end - count * MinimumInterval, and further
    /// back if that gives fewer runs, so that <see cref="CalculatePreviousRun"/> can continue from its last run.
    /// </summary>
    private (List<DateTimeOffset> Runs, bool All) IntervalRunsBefore(DateTimeOffset end, DateTimeOffset startAt, int count)
    {
        if (_stopAt is DateTimeOffset stopAt && end > stopAt)
        {
            end = stopAt;
        }
        // startAt is not a run unless the pattern matches it, so start from the first match.
        if (FindNext(startAt.AddSeconds(-1), false) is not DateTimeOffset first || first >= end)
        {
            return ([], true);
        }

        TimeSpan range = end - first;
        // Runs are at least one interval apart, so count runs take at least this long
        TimeSpan span = range.Ticks / count < Options.MinimumInterval.Ticks ? range : Options.MinimumInterval * count;
        while (true)
        {
            DateTimeOffset? run = span < range ? CalculatePreviousRun(startAt, end - span) : null;
            var runs = new Queue<DateTimeOffset>();
            for (DateTimeOffset? current = run ?? first; current is DateTimeOffset c && c < end; current = FindNext(c, true))
            {
                runs.Enqueue(c);
                if (runs.Count > count)
                {
                    runs.Dequeue();
                }
            }
            bool all = runs.Count == 0 || runs.Peek() == first;
            if (all || runs.Count == count || span >= range)
            {
                return (runs.ToList(), all);
            }
            span = span.Ticks > range.Ticks / 2 ? range : span * 2;
        }
    }

    private static DateTimeOffset TruncateToSecond(DateTimeOffset value) =>
        value.AddTicks(-(value.Ticks % TimeSpan.TicksPerSecond));

    private DateTimeOffset RoundUpToSecond(DateTimeOffset value)
    {
        long rest = value.Ticks % TimeSpan.TicksPerSecond;
        return _zone.ToZone(rest == 0 ? value : value.AddTicks(TimeSpan.TicksPerSecond - rest));
    }
}
