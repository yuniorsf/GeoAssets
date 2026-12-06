using GeoAssets.Shared.Interfaces;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;

namespace GeoAssets.Web.Services;

/// <summary>
/// Loads the server's order types — the ones it registers in code (the NeutralOperator vertical's shared-use types among
/// them, the only ones with a target policy) and the persisted ones — into the <see cref="OrderTypeRegistry"/>, over the
/// built-in defaults <c>AddOrderTypeRegistry</c> seeds.
/// <para><see cref="LoadAtStartupAsync"/> runs once at startup, before the first render (<c>Program.cs</c>). A session that
/// starts from the sign-in redirect has no token yet then (<see cref="AccessTokenNotAvailableException"/>), and the app moves
/// on to the page it signed in for without reloading — so it kept only the defaults for its whole life, and the create form
/// offered no order type for a map selection (XD01-516). <see cref="LoadOnSignIn"/>, called by <c>App</c> with the
/// <see cref="AuthenticationStateProvider"/> its components see, loads them as soon as the user is signed in: at once
/// when already, else on the next authenticated <see cref="AuthenticationStateProvider.AuthenticationStateChanged"/>. A
/// change that finds a load already running joins it, and loads again if that one ends for want of a token — it may have
/// asked for the token before the change brought it (XD01-590).</para>
/// <para>Any other failure — a vertical's host down or unreachable, its 401 or 5xx, an invalid answer — never stops the
/// client (XD01-568): it is logged as a warning, the built-in defaults stay, <see cref="Status"/> becomes
/// <see cref="OrderTypeCatalogStatus.Unavailable"/> (the service-order UI's notice), and the load is retried in the
/// background after <see cref="FirstRetryDelay"/>, doubling up to <see cref="MaxRetryDelay"/>, until it succeeds — and
/// whenever the service-order UI opens (<see cref="EnsureLoadedAsync"/>).</para>
/// <para>A load that reached only some of the sources (XD01-578: the routed repository returns the healthy ones' types and
/// names the others in <paramref name="sources"/>) registers what it got but is not a success: <see cref="Status"/> stays
/// <see cref="OrderTypeCatalogStatus.Unavailable"/> with those sources in <see cref="UnavailableSources"/>, and it is
/// retried like a failed one until every source answers.</para>
/// </summary>
internal sealed partial class OrderTypeCatalogLoader(
    OrderTypeRegistry registry,
    IOrderTypeRepository repository,
    TimeProvider clock,
    ILogger<OrderTypeCatalogLoader> logger,
    IWorkflowSourceAvailability? sources = null)
    : IOrderTypeCatalogState, IDisposable
{
    /// <summary>How long the first render waits for the startup load; a slower one goes on in the background.</summary>
    internal static readonly TimeSpan StartupBudget = TimeSpan.FromSeconds(10);

    /// <summary>The wait before the first background retry of a failed load.</summary>
    internal static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>The longest wait between two background retries.</summary>
    internal static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);

    private static readonly Task<bool> NothingToLoad = Task.FromResult(false);

    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _sync = new();
    private AuthenticationStateProvider? _authentication;
    /// <summary>The last load; its result is whether it ended for want of a token.</summary>
    private Task<bool>? _load;
    private bool _retryScheduled;
    private int _failures;
    private bool _disposed;
    private IReadOnlyList<string> _unavailableSources = [];

    public OrderTypeCatalogStatus Status { get; private set; }

    public IReadOnlyList<string> UnavailableSources => Volatile.Read(ref _unavailableSources);

    /// <summary>Whether the server's order types are in the registry.</summary>
    public bool IsLoaded => Status == OrderTypeCatalogStatus.Loaded;

    public event Action? StatusChanged;

    /// <summary>Failed loads in a row since the last success; the next background retry waits <see cref="RetryDelay"/> of it.</summary>
    internal int ConsecutiveFailures => Volatile.Read(ref _failures);

    /// <summary>
    /// The startup load: waits for it at most <see cref="StartupBudget"/> and never throws — a slower load finishes in the
    /// background, a failed one leaves the defaults (see the class remarks).
    /// </summary>
    public async Task LoadAtStartupAsync()
    {
        try
        {
            await LoadAsync().WaitAsync(StartupBudget, clock).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            LogStartupLoadSlow(logger, StartupBudget);
        }
    }

    /// <summary>
    /// Loads the server's order types unless they already are, joining a load in progress. Without a token yet it logs
    /// and leaves the defaults (<see cref="LoadOnSignIn"/> loads them later); any other failure is logged, makes
    /// <see cref="Status"/> <see cref="OrderTypeCatalogStatus.Unavailable"/> and schedules a background retry. Throws only
    /// <see cref="OperationCanceledException"/>, when <paramref name="ct"/> is cancelled — which stops the wait, not the
    /// load, so another caller still gets its outcome.
    /// </summary>
    public Task LoadAsync(CancellationToken ct = default) => StartOrJoinLoad(out _).WaitAsync(ct);

    public Task EnsureLoadedAsync(CancellationToken ct) => LoadAsync(ct);

    /// <summary>
    /// Loads the server's order types once the user is signed in, unless they already are loaded: checks
    /// <paramref name="authentication"/>'s current state, then each change of it, until a load succeeds. Call once,
    /// from the root component.
    /// </summary>
    public void LoadOnSignIn(AuthenticationStateProvider authentication)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        if (IsLoaded || _authentication is not null) return;

        _authentication = authentication;
        authentication.AuthenticationStateChanged += OnAuthenticationStateChanged;
        _ = LoadIfSignedInAsync(authentication.GetAuthenticationStateAsync());
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }

        StopWatching();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    /// <summary>The delay before the background retry that follows <paramref name="failures"/> failed loads in a row.</summary>
    internal static TimeSpan RetryDelay(int failures)
    {
        var delay = FirstRetryDelay;
        for (var i = 1; i < failures && delay < MaxRetryDelay; i++) delay += delay;
        return delay < MaxRetryDelay ? delay : MaxRetryDelay;
    }

    /// <summary>
    /// The load in progress, or a new one; a completed one once loaded or disposed. <paramref name="joined"/> tells
    /// whether it was already running.
    /// </summary>
    private Task<bool> StartOrJoinLoad(out bool joined)
    {
        lock (_sync)
        {
            joined = false;
            if (_disposed || IsLoaded) return NothingToLoad;
            if (_load is { IsCompleted: false } running)
            {
                joined = true;
                return running;
            }

            _load = LoadOnceAsync(_lifetime.Token);
            return _load;
        }
    }

    /// <summary>One load, shared by every caller while it runs; never faults (cancelled only when disposed). Answers
    /// whether it ended for want of a token.</summary>
    private async Task<bool> LoadOnceAsync(CancellationToken ct)
    {
        // Run the load after LoadAsync has published it, so its outcome (StatusChanged) is never raised under the lock.
        await Task.Yield();
        try
        {
            await registry.LoadFromAsync(repository, ct).ConfigureAwait(false);
        }
        catch (AccessTokenNotAvailableException)
        {
            LogNotSignedIn(logger);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            var failures = Interlocked.Increment(ref _failures);
            ScheduleRetry(RetryDelay(failures));
            LogUnavailable(logger, failures, RetryDelay(failures), ex);
            SetStatus(OrderTypeCatalogStatus.Unavailable, []);
            return false;
        }

        var missing = MissingSources();
        if (missing.Count > 0)
        {
            var failures = Interlocked.Increment(ref _failures);
            ScheduleRetry(RetryDelay(failures));
            LogPartlyLoaded(logger, string.Join(", ", missing), failures, RetryDelay(failures));
            SetStatus(OrderTypeCatalogStatus.Unavailable, missing);
            return false;
        }

        Volatile.Write(ref _failures, 0);
        StopWatching();
        SetStatus(OrderTypeCatalogStatus.Loaded, []);
        return false;
    }

    /// <summary>The sources the last merged read of the order types left out (none without an availability).</summary>
    private List<string> MissingSources() =>
        sources?.Unavailable
            .Where(source => source.Read == WorkflowSourceRead.OrderTypes)
            .Select(source => source.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? [];

    private void SetStatus(OrderTypeCatalogStatus status, IReadOnlyList<string> unavailableSources)
    {
        if (Status == status && UnavailableSources.SequenceEqual(unavailableSources, StringComparer.Ordinal)) return;
        Volatile.Write(ref _unavailableSources, unavailableSources);
        Status = status;
        StatusChanged?.Invoke();
    }

    /// <summary>
    /// Schedules one background retry after <paramref name="delay"/> unless one is pending already; a retry that fails again
    /// schedules the next. The timer is registered before this returns.
    /// </summary>
    private void ScheduleRetry(TimeSpan delay)
    {
        CancellationToken ct;
        lock (_sync)
        {
            if (_disposed || _retryScheduled) return;
            _retryScheduled = true;
            ct = _lifetime.Token;
        }

        _ = RetryAfterAsync(delay, ct);
    }

    private async Task RetryAfterAsync(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, clock, ct).ConfigureAwait(false);
            lock (_sync) _retryScheduled = false;
            await LoadAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Disposed: the app is shutting down.
        }
    }

    private void OnAuthenticationStateChanged(Task<AuthenticationState> state) => _ = LoadIfSignedInAsync(state);

    /// <summary>Never faults: it runs fire-and-forget from an event, so a failure is logged and the next change retries.</summary>
    private async Task LoadIfSignedInAsync(Task<AuthenticationState> state)
    {
        try
        {
            var current = await state.ConfigureAwait(false);
            if (IsLoaded || current.User.Identity?.IsAuthenticated != true) return;

            // A load already running may have asked for the token before this change brought it: when it ends for want
            // of one, load again rather than lose the change (XD01-590).
            if (await StartOrJoinLoad(out var joined).ConfigureAwait(false) && joined)
                await LoadAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogLoadFailed(logger, ex);
        }
    }

    private void StopWatching()
    {
        if (_authentication is null) return;
        _authentication.AuthenticationStateChanged -= OnAuthenticationStateChanged;
        _authentication = null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not load the server's order types — not signed in yet; using the built-in defaults until sign-in.")]
    private static partial void LogNotSignedIn(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not load the server's order types after sign-in; using the built-in defaults.")]
    private static partial void LogLoadFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not load the server's order types (failure {Failures} in a row); offering the built-in defaults and retrying in {RetryDelay}.")]
    private static partial void LogUnavailable(ILogger logger, int failures, TimeSpan retryDelay, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loaded the order types of the reachable sources only; {Sources} failed (load {Failures} in a row without them) and is retried in {RetryDelay}.")]
    private static partial void LogPartlyLoaded(ILogger logger, string sources, int failures, TimeSpan retryDelay);

    [LoggerMessage(Level = LogLevel.Information, Message = "The server's order types did not load within {Budget}; starting with the built-in defaults while the load goes on.")]
    private static partial void LogStartupLoadSlow(ILogger logger, TimeSpan budget);
}
