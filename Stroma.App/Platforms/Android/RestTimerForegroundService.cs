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
    public const string ExtraEndUtcTicks = "end_utc_ticks";

    private CancellationTokenSource? _cts;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        EnsureChannel();

        long ticks = intent?.GetLongExtra(ExtraEndUtcTicks, 0) ?? 0;
        bool valid = ticks > 0 && ticks <= DateTimeOffset.MaxValue.Ticks;
        DateTimeOffset endUtc = valid ? new DateTimeOffset(ticks, TimeSpan.Zero) : DateTimeOffset.UtcNow;
        // A foreground start must be acknowledged even when delivery was delayed.
        Notification initial = BuildNotification(endUtc);
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            StartForeground(NotificationId, initial, global::Android.Content.PM.ForegroundService.TypeSpecialUse);
        }
        else
        {
            StartForeground(NotificationId, initial);
        }

        StopCountdown();
        if (endUtc <= DateTimeOffset.UtcNow)
        {
            if (valid)
            {
                NotifyFinished(endUtc);
            }
            StopTimer();
            return StartCommandResult.NotSticky;
        }

        _cts = new CancellationTokenSource();
        _ = RunLoopAsync(endUtc, _cts.Token);

        return StartCommandResult.NotSticky;
    }

    private async Task RunLoopAsync(DateTimeOffset endUtc, CancellationToken ct)
    {
        try
        {
            TimeSpan remaining = endUtc - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining, ct);
            }
            ct.ThrowIfCancellationRequested();
            NotifyFinished(endUtc);
            StopTimer();
        }
        catch (System.OperationCanceledException) { }
    }

    private void NotifyFinished(DateTimeOffset deadline)
    {
        if (Services.RestAlerts.Deadline != deadline.UtcTicks)
        {
            return;
        }
        if (Services.RestAlerts.TrySend())
        {
            return;
        }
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

    private void StopCountdown()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    private void StopTimer()
    {
        StopCountdown();
        StopForeground(StopForegroundFlags.Remove);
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

    private Notification BuildNotification(DateTimeOffset endUtc)
    {
        Intent openIntent = new(this, typeof(MainActivity));
        openIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        PendingIntent? pending = PendingIntent.GetActivity(
            this, 0, openIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        return new NotificationCompat.Builder(this, ChannelId)
            .SetContentTitle("Отдых между подходами")!
            .SetWhen(endUtc.ToUnixTimeMilliseconds())!
            .SetShowWhen(true)!
            .SetUsesChronometer(true)!
            .SetChronometerCountDown(true)!
            .SetSmallIcon(global::Android.Resource.Drawable.IcLockIdleAlarm)!
            .SetLocalOnly(true)!
            .SetOngoing(true)!
            .SetOnlyAlertOnce(true)!
            .SetContentIntent(pending)!
            .Build()!;
    }

    public override void OnDestroy()
    {
        StopCountdown();
        base.OnDestroy();
    }
}
