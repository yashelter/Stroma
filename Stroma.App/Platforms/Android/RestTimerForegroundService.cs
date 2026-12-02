using Android.App;
using Android.Content;
using Android.Media;
using Android.OS;
using AndroidX.Core.App;

namespace Stroma.App.Platforms.Android;

[Service(Name = "com.stroma.diary.RestTimerForegroundService", Exported = false)]
public sealed class RestTimerForegroundService : Service
{
    public const string ChannelId = "sport_rest_timer";
    public const int NotificationId = 2042;
    public const string ActionStart = "com.stroma.diary.REST_START";
    public const string ActionStop = "com.stroma.diary.REST_STOP";
    public const string ExtraEndUtcTicks = "end_utc_ticks";

    private CancellationTokenSource? _cts;
    private long _endUtcTicks;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        EnsureChannel();

        if (intent?.Action == ActionStop)
        {
            StopTimer();
            return StartCommandResult.NotSticky;
        }

        if (intent != null && intent.HasExtra(ExtraEndUtcTicks))
        {
            _endUtcTicks = intent.GetLongExtra(ExtraEndUtcTicks, 0);
        }

        if (_endUtcTicks <= DateTimeOffset.UtcNow.Ticks)
        {
            StopTimer();
            return StartCommandResult.NotSticky;
        }

        Notification initial = BuildNotification(FormatRemaining(_endUtcTicks));
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            StartForeground(NotificationId, initial, global::Android.Content.PM.ForegroundService.TypeSpecialUse);
        }
        else
        {
            StartForeground(NotificationId, initial);
        }

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        _ = RunLoopAsync(_cts.Token);

        return StartCommandResult.Sticky;
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            NotificationManager? mgr = (NotificationManager?)GetSystemService(NotificationService);
            while (!ct.IsCancellationRequested)
            {
                long remainingTicks = _endUtcTicks - DateTimeOffset.UtcNow.Ticks;
                if (remainingTicks <= 0)
                {
                    NotifyFinished();
                    StopTimer();
                    break;
                }

                mgr?.Notify(NotificationId, BuildNotification(FormatRemaining(_endUtcTicks)));
                await Task.Delay(1000, ct);
            }
        }
        catch (System.OperationCanceledException) { }
    }

    private void NotifyFinished()
    {
        try
        {
            Vibrator? vibrator = OperatingSystem.IsAndroidVersionAtLeast(31)
                ? ((VibratorManager?)GetSystemService(VibratorManagerService))?.DefaultVibrator
                : (Vibrator?)GetSystemService(VibratorService);

            if (vibrator != null && vibrator.HasVibrator)
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(26))
                {
                    vibrator.Vibrate(VibrationEffect.CreateWaveform(new long[] { 0, 220, 120, 220 }, -1));
                }
                else
                {
#pragma warning disable CA1422
                    vibrator.Vibrate(350);
#pragma warning restore CA1422
                }
            }

            global::Android.Net.Uri? sound = RingtoneManager.GetDefaultUri(RingtoneType.Notification);
            if (sound != null)
            {
                Ringtone? ringtone = RingtoneManager.GetRingtone(ApplicationContext, sound);
                ringtone?.Play();
            }
        }
        catch
        {
            // Ignore audio/vibration errors on restricted devices
        }
    }

    private void StopTimer()
    {
        _cts?.Cancel();
        _cts = null;
        if (OperatingSystem.IsAndroidVersionAtLeast(24))
        {
            StopForeground(StopForegroundFlags.Remove);
        }
        else
        {
#pragma warning disable CA1422
            StopForeground(true);
#pragma warning restore CA1422
        }
        StopSelf();
    }

    private void EnsureChannel()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) { return; }
        NotificationManager? mgr = (NotificationManager?)GetSystemService(NotificationService);
        if (mgr?.GetNotificationChannel(ChannelId) != null) { return; }
        NotificationChannel channel = new(ChannelId, "Таймер отдыха Stroma", NotificationImportance.Low)
        {
            Description = "Обратный отсчёт отдыха между подходами"
        };
        mgr?.CreateNotificationChannel(channel);
    }

    private Notification BuildNotification(string remaining)
    {
        Intent openIntent = new(this, typeof(MainActivity));
        openIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        PendingIntent? pending = PendingIntent.GetActivity(
            this, 0, openIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        return new NotificationCompat.Builder(this, ChannelId)
            .SetContentTitle("Отдых между подходами")!
            .SetContentText($"Осталось: {remaining}")!
            .SetSmallIcon(global::Android.Resource.Drawable.IcLockIdleAlarm)!
            .SetOngoing(true)!
            .SetOnlyAlertOnce(true)!
            .SetContentIntent(pending)!
            .Build()!;
    }

    private static string FormatRemaining(long endUtcTicks)
    {
        double secs = Math.Max(0, Math.Ceiling(TimeSpan.FromTicks(endUtcTicks - DateTimeOffset.UtcNow.Ticks).TotalSeconds));
        return TimeSpan.FromSeconds(secs).ToString(@"mm\:ss");
    }

    public override void OnDestroy()
    {
        _cts?.Cancel();
        base.OnDestroy();
    }
}
