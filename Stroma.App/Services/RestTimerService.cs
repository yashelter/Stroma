namespace Stroma.App.Services;

public sealed class RestTimerService : IRestTimerService
{
#if ANDROID
    private const string NOTIFICATIONS_REQUESTED = "stroma_notifications_requested";
    private const int NOTIFICATIONS_REQUEST_CODE = 1001;
    private bool _platformStarted;
#endif
    private const string PrefEndTicks = "sport_rest_end_utc";
    private const string PrefPausedSeconds = "sport_rest_paused_sec";

    private readonly PeriodicTimer _timer = new(TimeSpan.FromMilliseconds(500));
    private readonly CancellationTokenSource _cts = new();
    private DateTimeOffset? _endUtc;
    private int? _pausedSeconds;

    public bool IsRunning => _endUtc.HasValue && _endUtc.Value > DateTimeOffset.UtcNow && !_pausedSeconds.HasValue;
    public bool IsPaused => _pausedSeconds.HasValue;
    public int RemainingSeconds => _pausedSeconds
        ?? (_endUtc.HasValue ? (int)Math.Max(0, Math.Ceiling((_endUtc.Value - DateTimeOffset.UtcNow).TotalSeconds)) : 0);

    public string FormattedRemaining => TimeSpan.FromSeconds(RemainingSeconds).ToString(@"mm\:ss");

    public event Action? Changed;
    public event Action? Completed;

    public RestTimerService()
    {
        long savedTicks = Preferences.Default.Get(PrefEndTicks, 0L);
        int savedPaused = Preferences.Default.Get(PrefPausedSeconds, -1);
        if (savedPaused >= 0)
        {
            _pausedSeconds = savedPaused;
        }
        else if (savedTicks > DateTimeOffset.UtcNow.Ticks)
        {
            _endUtc = new DateTimeOffset(savedTicks, TimeSpan.Zero);
            StartPlatformService(_endUtc.Value);
        }
        else
        {
            ClearPrefs();
        }
        _ = RunLoopAsync(_cts.Token);
    }

    public void Start(int seconds)
    {
        if (seconds <= 0) { Skip(); return; }
#if ANDROID
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && Platform.CurrentActivity is { } activity &&
            !Preferences.Default.Get(NOTIFICATIONS_REQUESTED, false))
        {
            Preferences.Default.Set(NOTIFICATIONS_REQUESTED, true);
            if (activity.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != global::Android.Content.PM.Permission.Granted)
            {
                activity.RequestPermissions([global::Android.Manifest.Permission.PostNotifications], NOTIFICATIONS_REQUEST_CODE);
            }
        }
#endif
        _pausedSeconds = null;
        _endUtc = DateTimeOffset.UtcNow.AddSeconds(seconds);
        SavePrefs();
        StartPlatformService(_endUtc.Value);
        Changed?.Invoke();
    }

    public void AddSeconds(int seconds)
    {
        if (_pausedSeconds.HasValue)
        {
            _pausedSeconds = Math.Max(0, _pausedSeconds.Value + seconds);
        }
        else if (_endUtc.HasValue)
        {
            _endUtc = _endUtc.Value.AddSeconds(seconds);
            if (_endUtc.Value <= DateTimeOffset.UtcNow) { Skip(); return; }
            StartPlatformService(_endUtc.Value);
        }
        SavePrefs();
        Changed?.Invoke();
    }

    public void Pause()
    {
        if (_endUtc.HasValue)
        {
            _pausedSeconds = RemainingSeconds;
            _endUtc = null;
            StopPlatformService();
            SavePrefs();
            Changed?.Invoke();
        }
    }

    public void Resume()
    {
        if (_pausedSeconds.HasValue)
        {
            Start(_pausedSeconds.Value);
        }
    }

    public void Skip()
    {
        _endUtc = null;
        _pausedSeconds = null;
        ClearPrefs();
        StopPlatformService();
        Changed?.Invoke();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            while (await _timer.WaitForNextTickAsync(ct))
            {
                if (_endUtc.HasValue && !_pausedSeconds.HasValue)
                {
                    if (_endUtc.Value <= DateTimeOffset.UtcNow)
                    {
                        _endUtc = null;
                        ClearPrefs();
#if ANDROID
                        if (!_platformStarted && Vibration.Default.IsSupported)
                        {
                            Vibration.Default.Vibrate(TimeSpan.FromMilliseconds(250));
                        }
#endif
                        Completed?.Invoke();
                    }
                    Changed?.Invoke();
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void StartPlatformService(DateTimeOffset endUtc)
    {
#if ANDROID
        global::Android.Content.Context context = global::Android.App.Application.Context;
        using global::Android.Content.Intent intent = new(context, typeof(Platforms.Android.RestTimerForegroundService));
        intent.SetAction(Platforms.Android.RestTimerForegroundService.ActionStart);
        intent.PutExtra(Platforms.Android.RestTimerForegroundService.ExtraEndUtcTicks, endUtc.UtcTicks);
        try
        {
            _platformStarted = context.StartForegroundService(intent) != null;
        }
        catch (Java.Lang.IllegalStateException)
        {
            _platformStarted = false;
        }
        catch (Java.Lang.SecurityException)
        {
            _platformStarted = false;
        }
#endif
    }

    private static void StopPlatformService()
    {
#if ANDROID
        global::Android.Content.Context context = global::Android.App.Application.Context;
        using global::Android.Content.Intent intent = new(context, typeof(Platforms.Android.RestTimerForegroundService));
        context.StopService(intent);
#endif
    }

    private void SavePrefs()
    {
        if (_endUtc.HasValue) { Preferences.Default.Set(PrefEndTicks, _endUtc.Value.UtcTicks); }
        else { Preferences.Default.Remove(PrefEndTicks); }

        if (_pausedSeconds.HasValue) { Preferences.Default.Set(PrefPausedSeconds, _pausedSeconds.Value); }
        else { Preferences.Default.Remove(PrefPausedSeconds); }
    }

    private static void ClearPrefs()
    {
        Preferences.Default.Remove(PrefEndTicks);
        Preferences.Default.Remove(PrefPausedSeconds);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _timer.Dispose();
        _cts.Dispose();
    }
}
