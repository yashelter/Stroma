using Android.App;
using Android.Content;
using Android.Content.PM;

namespace Stroma.App.Platforms.Android;

[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class InstallResultReceiver : BroadcastReceiver
{
    public const string Action = "com.stroma.diary.INSTALL_RESULT";

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent == null) { return; }

        PackageInstallStatus status = (PackageInstallStatus)intent.GetIntExtra(PackageInstaller.ExtraStatus, -1);
        if (status == PackageInstallStatus.PendingUserAction)
        {
            Intent? confirm = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? intent.GetParcelableExtra(Intent.ExtraIntent, Java.Lang.Class.FromType(typeof(Intent))) as Intent
#pragma warning disable CA1422
                : (Intent?)intent.GetParcelableExtra(Intent.ExtraIntent);
#pragma warning restore CA1422
            if (confirm != null)
            {
                confirm.AddFlags(ActivityFlags.NewTask);
                context.StartActivity(confirm);
            }
        }
    }
}
