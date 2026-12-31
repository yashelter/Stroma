#if ANDROID
using Android.App;
using Android.Content;
using AndroidX.Core.App;
#endif

namespace Stroma.App.Services;

public static class RestAlerts
{
    private const string ENABLED_KEY = "rest_alerts_enabled";
    private const string INTERVAL_KEY = "interval_alerts_enabled";
    private const string SOUND_KEY = "interval_sound";
    private const string VIBRATE_KEY = "interval_vibrate";
    private const string PREPARE_KEY = "interval_prepare";
    private const int DEFAULT_PREPARATION = 5;
    public static int Preparation { get => Preferences.Default.Get(PREPARE_KEY, DEFAULT_PREPARATION); set => Preferences.Default.Set(PREPARE_KEY, value); }
    public static bool Sound { get => Preferences.Default.Get(SOUND_KEY, true); set => Preferences.Default.Set(SOUND_KEY, value); }
    public static bool Vibrate { get => Preferences.Default.Get(VIBRATE_KEY, true); set => Preferences.Default.Set(VIBRATE_KEY, value); }
    public static bool Intervals => Preferences.Default.Get(INTERVAL_KEY, false);
    private const string REST_DEADLINE = "rest_alert_deadline";
    public static long Deadline
    {
        get => Preferences.Default.Get(REST_DEADLINE, 0L);
        set => Preferences.Default.Set(REST_DEADLINE, value);
    }
    public static bool Pending
    {
        get
        {
            long end = Deadline;
            return Enabled && end > 0 && end <= DateTimeOffset.UtcNow.UtcTicks;
        }
    }
    public static bool Enabled => Preferences.Default.Get(ENABLED_KEY, false);

    public static void Disable(bool interval = false)
    {
        Preferences.Default.Set(interval ? INTERVAL_KEY : ENABLED_KEY, false);
#if ANDROID
        Manager?.Cancel(interval ? INTERVAL_ID : ALERT_ID);
#endif
    }

#if ANDROID
    private const string CHANNEL_ID = "sport_rest_finished";
    private const string INTERVAL_CHANNEL = "sport_interval_change";
    private const int ALERT_ID = 2043;
    private const int INTERVAL_ID = 2044;
    private static Context Context => global::Android.App.Application.Context;
    private static NotificationManager? Manager =>
        Context.GetSystemService(global::Android.Content.Context.NotificationService) as NotificationManager;

    public static async Task<bool> EnableAsync(bool interval = false, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
            await Permissions.RequestAsync<Permissions.PostNotifications>() != PermissionStatus.Granted)
        {
            return false;
        }
        if (Manager is not { } manager || !manager.AreNotificationsEnabled())
        {
            return false;
        }
        string id = interval ? INTERVAL_CHANNEL : CHANNEL_ID;
        NotificationChannel channel = new(id, interval ? "Смена интервала" : "Конец отдыха", NotificationImportance.High);
        channel.EnableVibration(!interval);
        if (interval)
        {
            channel.SetSound(null, null);
        }
        manager.CreateNotificationChannel(channel);
        if (manager.GetNotificationChannel(id)?.Importance == NotificationImportance.None)
        {
            return false;
        }
        Preferences.Default.Set(interval ? INTERVAL_KEY : ENABLED_KEY, true);
        return true;
    }

    public static void Clear()
    {
        Deadline = 0;
        Manager?.Cancel(ALERT_ID);
        Manager?.Cancel(INTERVAL_ID);
    }

    public static bool TrySend(bool test = false, string? interval = null)
    {
        string id = interval == null ? CHANNEL_ID : INTERVAL_CHANNEL;
        if (!(interval == null ? Enabled : Intervals) || Manager is not { } manager || !manager.AreNotificationsEnabled() ||
            manager.GetNotificationChannel(id)?.Importance is null or NotificationImportance.None)
        {
            return false;
        }
        Intent open = new(Context, typeof(MainActivity));
        open.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        PendingIntent? pending = PendingIntent.GetActivity(Context, ALERT_ID, open,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        Notification notification = new NotificationCompat.Builder(Context, id)
            .SetSmallIcon(global::Android.Resource.Drawable.IcLockIdleAlarm)!
            .SetContentTitle(test ? "Проверка уведомлений Stroma" : interval == null ? "Отдых завершён" : "Смена интервала")!
            .SetContentText(test ? "Проверьте уведомления на часах." : interval ?? "Время следующего подхода.")!
            .SetContentIntent(pending)!
            .SetAutoCancel(true)!
            .Build()!;
        try
        {
            manager.Notify(interval == null ? ALERT_ID : INTERVAL_ID, notification);
            return true;
        }
        catch (Java.Lang.SecurityException)
        {
            return false;
        }
    }
    public static void Signal(string? interval)
    {
        try
        {
            PlaySignal(interval);
        }
        catch (Java.Lang.SecurityException)
        {
            // Device restrictions must not prevent recording an interval.
        }
    }

    private static void PlaySignal(string? interval)
    {
        if (interval != null && Intervals)
        {
            TrySend(interval: interval);
        }
        if (Vibrate && Vibration.Default.IsSupported)
        {
            const int SIGNAL_MS = 180;
            Vibration.Default.Vibrate(TimeSpan.FromMilliseconds(SIGNAL_MS));
        }
        if (Sound)
        {
            global::Android.Net.Uri? uri = global::Android.Media.RingtoneManager.GetDefaultUri(global::Android.Media.RingtoneType.Notification);
            if (uri != null)
            {
                global::Android.Media.RingtoneManager.GetRingtone(Context, uri)?.Play();
            }
        }
    }
#else
    public static void Signal(string? interval) { }
    public static Task<bool> EnableAsync(bool interval = false, CancellationToken ct = default) => Task.FromResult(false);
    public static bool TrySend(bool test = false, string? interval = null) => false;
    public static void Clear() { }
#endif
}
