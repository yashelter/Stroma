using Android.App;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.View;

namespace Stroma.App;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, WindowSoftInputMode = global::Android.Views.SoftInput.AdjustResize, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        global::Android.Views.View? content = FindViewById(global::Android.Resource.Id.Content);
        if (content != null)
        {
            ViewCompat.SetOnApplyWindowInsetsListener(content, new SystemBarsPaddingListener());
        }
    }

    internal void ApplySystemTheme(bool light)
    {
        if (Window is { } window && WindowCompat.GetInsetsController(window, window.DecorView) is { } controller)
        {
            controller.AppearanceLightStatusBars = light;
            controller.AppearanceLightNavigationBars = light;
            window.DecorView.SetBackgroundColor(global::Android.Graphics.Color.ParseColor(light ? "#f0f4fb" : "#0e1728"));
        }
    }

    private sealed class SystemBarsPaddingListener : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        public WindowInsetsCompat OnApplyWindowInsets(global::Android.Views.View? v, WindowInsetsCompat? insets)
        {
            if (v != null && insets != null)
            {
                AndroidX.Core.Graphics.Insets? bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.DisplayCutout());
                AndroidX.Core.Graphics.Insets? ime = insets.GetInsets(WindowInsetsCompat.Type.Ime());
                v.SetPadding(bars?.Left ?? 0, bars?.Top ?? 0, bars?.Right ?? 0, Math.Max(bars?.Bottom ?? 0, ime?.Bottom ?? 0));
            }
            return WindowInsetsCompat.Consumed!;
        }
    }
}
