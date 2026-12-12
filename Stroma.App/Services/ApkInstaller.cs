#if ANDROID
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Provider;
using Stroma.App.Platforms.Android;
#endif

namespace Stroma.App.Services;

public sealed class ApkInstaller : IApkInstaller
{
    public Task<string?> InstallAsync(string apkPath, CancellationToken ct = default)
    {
#if ANDROID
        return Task.Run<string?>(async () =>
        {
            try
            {
                Context context = global::Android.App.Application.Context;
                PackageManager pm = context.PackageManager!;

                if (!pm.CanRequestPackageInstalls())
                {
                    Intent settings = new(Settings.ActionManageUnknownAppSources, global::Android.Net.Uri.Parse("package:" + context.PackageName));
                    settings.AddFlags(ActivityFlags.NewTask);
                    context.StartActivity(settings);
                    return "Разрешите установку из этого приложения в настройках и нажмите «Обновить» ещё раз.";
                }

                PackageInstaller installer = pm.PackageInstaller;
                PackageInstaller.SessionParams parameters = new(PackageInstallMode.FullInstall);
                int sessionId = installer.CreateSession(parameters);
                try
                {
                    using PackageInstaller.Session session = installer.OpenSession(sessionId);
                    long length = new FileInfo(apkPath).Length;
                    using (FileStream input = File.OpenRead(apkPath))
                    using (Stream output = session.OpenWrite("stroma-update", 0, length))
                    {
                        await input.CopyToAsync(output, ct);
                        await output.FlushAsync(ct);
                        session.Fsync(output);
                    }

                    Intent resultIntent = new(context, typeof(InstallResultReceiver));
                    resultIntent.SetAction(InstallResultReceiver.Action);
                    PendingIntentFlags flags = PendingIntentFlags.UpdateCurrent;
                    if (OperatingSystem.IsAndroidVersionAtLeast(31))
                    {
                        flags |= PendingIntentFlags.Mutable;
                    }
                    PendingIntent pending = PendingIntent.GetBroadcast(
                        context, sessionId, resultIntent, flags)!;
                    ct.ThrowIfCancellationRequested();
                    session.Commit(pending.IntentSender!);
                }
                catch
                {
                    installer.AbandonSession(sessionId);
                    throw;
                }
                return null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            // PackageInstaller exceptions must be converted to UI status at this platform boundary.
            catch (Exception ex)
            {
                return "Не удалось запустить установку: " + ex.Message;
            }
        }, ct);
#else
        return Task.Run<string?>(async () =>
        {
            await Launcher.Default.OpenAsync(new OpenFileRequest("Stroma", new ReadOnlyFile(apkPath)));
            return null;
        }, ct);
#endif
    }
}
