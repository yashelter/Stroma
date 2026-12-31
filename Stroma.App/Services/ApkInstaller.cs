#if ANDROID
using Android.Content;
using Android.Provider;
using FileProvider = AndroidX.Core.Content.FileProvider;
#endif

namespace Stroma.App.Services;

public sealed class ApkInstaller : IApkInstaller
{
#if ANDROID
    private const string APK_TYPE = "application/vnd.android.package-archive";
    private const string PROVIDER_SUFFIX = ".fileProvider";
#endif

    public Task<string?> InstallAsync(string apkPath, CancellationToken ct = default)
    {
#if ANDROID
        return MainThread.InvokeOnMainThreadAsync<string?>(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (Platform.CurrentActivity is not { IsFinishing: false, IsDestroyed: false, HasWindowFocus: true } activity)
            {
                return "Обновление скачано. Вернитесь в Stroma и нажмите «Установить».";
            }

            try
            {
                if (!activity.PackageManager!.CanRequestPackageInstalls())
                {
                    using Intent settings = new(Settings.ActionManageUnknownAppSources,
                        global::Android.Net.Uri.Parse("package:" + activity.PackageName));
                    activity.StartActivity(settings);
                    return "Разрешите установку из Stroma, вернитесь и нажмите «Установить».";
                }

                using Java.IO.File apk = new(apkPath);
                using global::Android.Net.Uri? uri = FileProvider.GetUriForFile(activity, activity.PackageName + PROVIDER_SUFFIX, apk);
                if (uri == null)
                {
                    return "Не удалось передать файл обновления установщику.";
                }
                using Intent view = new(Intent.ActionView);
                view.SetDataAndType(uri, APK_TYPE);
                view.AddFlags(ActivityFlags.GrantReadUriPermission);
                activity.StartActivity(view);
                return null;
            }
            catch (ActivityNotFoundException)
            {
                return "Не удалось открыть системный установщик Android. Проверьте, включён ли он.";
            }
            catch (Java.Lang.SecurityException)
            {
                return "Android запретил открытие APK. Проверьте разрешение на установку приложений из Stroma.";
            }
        });
#else
        return Task.Run<string?>(async () =>
        {
            await Launcher.Default.OpenAsync(new OpenFileRequest("Stroma", new ReadOnlyFile(apkPath)));
            return null;
        }, ct);
#endif
    }
}
