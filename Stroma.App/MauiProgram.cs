using Microsoft.Extensions.Logging;
using Stroma.App.Services;
using Stroma.Core;

namespace Stroma.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
            });

        builder.Services.AddMauiBlazorWebView();

        string dbPath = Path.Combine(FileSystem.AppDataDirectory, "stroma.db");
        builder.Services.AddSingleton<ISportRepository>(_ => new SqliteSportRepository(dbPath));
        builder.Services.AddSingleton<IRestTimerService, RestTimerService>();
        builder.Services.AddSingleton<IPlatformBridge, PlatformBridge>();
        builder.Services.AddSingleton<IApkInstaller, ApkInstaller>();
        builder.Services.AddSingleton<AppUpdateService>();
        builder.Services.AddSingleton<SportAppState>();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
