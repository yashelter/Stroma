#if ANDROID
using Android.App;
using Android.Content;
using AndroidX.Core.App;
#endif

namespace Stroma.App.Services;

public static class RestAlerts
{
    private const string ENABLED_KEY = "rest_alerts_enabled";
    public static bool Enabled => Preferences.Default.Get(ENABLED_KEY, false);

    public static void Disable()
    {
        Preferences.Default.Set(ENABLED_KEY, false);
        Clear();
    }

#if ANDROID
    private const string CHANNEL_ID = "sport_rest_finished";
    private const int ALERT_ID = 2043;
    private static Context Context => global::Android.App.Application.Context;
    private static NotificationManager? Manager =>
        Context.GetSystemService(global::Android.Content.Context.NotificationService) as NotificationManager;

    public static async Task<bool> EnableAsync(CancellationToken ct = default)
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
        NotificationChannel channel = new(CHANNEL_ID, "Конец отдыха", NotificationImportance.High);
        channel.EnableVibration(true);
        manager.CreateNotificationChannel(channel);
        if (manager.GetNotificationChannel(CHANNEL_ID)?.Importance == NotificationImportance.None)
        {
            return false;
        }
        Preferences.Default.Set(ENABLED_KEY, true);
        return true;
    }

    public static void Clear() => Manager?.Cancel(ALERT_ID);

    public static bool TrySend(bool test = false)
    {
        if (!Enabled || Manager is not { } manager || !manager.AreNotificationsEnabled() ||
            manager.GetNotificationChannel(CHANNEL_ID)?.Importance is null or NotificationImportance.None)
        {
            return false;
        }
        Intent open = new(Context, typeof(MainActivity));
        open.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        PendingIntent? pending = PendingIntent.GetActivity(Context, ALERT_ID, open,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        Notification notification = new NotificationCompat.Builder(Context, CHANNEL_ID)
            .SetSmallIcon(global::Android.Resource.Drawable.IcLockIdleAlarm)!
            .SetContentTitle(test ? "Проверка уведомлений Stroma" : "Отдых завершён")!
            .SetContentText(test ? "Проверьте уведомления на часах." : "Время следующего подхода.")!
            .SetContentIntent(pending)!
            .SetAutoCancel(true)!
            .Build()!;
        try
        {
            manager.Notify(ALERT_ID, notification);
            return true;
        }
        catch (Java.Lang.SecurityException)
        {
            return false;
        }
    }
#else
    public static Task<bool> EnableAsync(CancellationToken ct = default) => Task.FromResult(false);
    public static bool TrySend(bool test = false) => false;
    public static void Clear() { }
#endif
}
