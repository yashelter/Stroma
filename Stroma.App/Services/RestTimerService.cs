namespace Stroma.App.Services;

public sealed class RestTimerService : IRestTimerService
{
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
                        StopPlatformService();
                        NotifyLocalFallback();
                        Completed?.Invoke();
                    }
                    Changed?.Invoke();
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private static void NotifyLocalFallback()
    {
#if ANDROID
        // Handled by RestTimerForegroundService when in background; vibrate in foreground too
        try { Vibration.Default.Vibrate(TimeSpan.FromMilliseconds(250)); } catch { }
#endif
    }

    private static void StartPlatformService(DateTimeOffset endUtc)
    {
#if ANDROID
        try
        {
            var context = global::Android.App.Application.Context;
            var intent = new global::Android.Content.Intent(context, typeof(Platforms.Android.RestTimerForegroundService));
            intent.SetAction(Platforms.Android.RestTimerForegroundService.ActionStart);
            intent.PutExtra(Platforms.Android.RestTimerForegroundService.ExtraEndUtcTicks, endUtc.UtcTicks);
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                context.StartForegroundService(intent);
            else
                context.StartService(intent);
        }
        catch { }
#endif
    }

    private static void StopPlatformService()
    {
#if ANDROID
        try
        {
            var context = global::Android.App.Application.Context;
            var intent = new global::Android.Content.Intent(context, typeof(Platforms.Android.RestTimerForegroundService));
            intent.SetAction(Platforms.Android.RestTimerForegroundService.ActionStop);
            context.StartService(intent);
        }
        catch { }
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
