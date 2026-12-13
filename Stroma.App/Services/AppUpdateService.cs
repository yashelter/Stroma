using Stroma.Core.Updates;

namespace Stroma.App.Services;

public sealed class AppUpdateService
{
    public const string Repository = "yashelter/Stroma";
    private const string SkippedTagPref = "stroma_update_skipped_tag";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private readonly IApkInstaller _installer;

    public AppUpdateService(IApkInstaller installer)
    {
        _installer = installer;
    }

    public string CurrentVersion => AppInfo.Current.VersionString;
    public AvailableUpdate? Available { get; private set; }
    public bool IsChecking { get; private set; }
    public int? DownloadPercent { get; private set; }
    public string Status { get; private set; } = "";
    public bool IsBusy { get; private set; }

    public event Action? Changed;

    /// <summary>Checks the latest 10 GitHub releases. Manual checks ignore a previously dismissed version.</summary>
    public async Task CheckAsync(bool manual = false)
    {
        if (IsChecking || IsBusy) { return; }
        IsChecking = true;
        if (manual) { Status = "Проверяем обновления..."; }
        Changed?.Invoke();

        try
        {
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(20));
            AvailableUpdate? update = await UpdateChecker.CheckAsync(Http, Repository, CurrentVersion, cts.Token);

            if (update != null && !manual && Preferences.Default.Get(SkippedTagPref, "") == update.Tag)
            {
                update = null;
            }

            Available = update;
            if (manual)
            {
                Status = update == null ? $"Установлена актуальная версия ({CurrentVersion})." : $"Доступна версия {update.Tag}.";
            }
        }
        catch (Exception) when (!manual)
        {
            // Silent on automatic checks (offline, rate limit, etc.)
        }
        catch (Exception ex)
        {
            Status = "Не удалось проверить обновления: " + ex.Message;
        }
        finally
        {
            IsChecking = false;
            Changed?.Invoke();
        }
    }

    public void Dismiss()
    {
        if (Available != null) { Preferences.Default.Set(SkippedTagPref, Available.Tag); }
        Available = null;
        Status = "";
        Changed?.Invoke();
    }

    internal void ReportInstallation(string message)
    {
        Status = message;
        Changed?.Invoke();
    }

    public async Task DownloadAndInstallAsync(CancellationToken ct = default)
    {
        AvailableUpdate? update = Available;
        if (update == null || IsBusy || IsChecking) { return; }

        string folder = Path.Combine(FileSystem.CacheDirectory, "updates");
        string path = Path.Combine(folder, update.Asset.Name);
        IsBusy = true;
        Status = "Скачиваем обновление…";
        Changed?.Invoke();
        Progress<int>? progress = null;
        try
        {
            if (Directory.Exists(folder))
            {
                foreach (string old in Directory.GetFiles(folder)) { File.Delete(old); }
            }

            progress = new Progress<int>(percent =>
            {
                if (progress == null)
                {
                    return;
                }
                DownloadPercent = percent;
                Changed?.Invoke();
            });
            await UpdateChecker.DownloadAsync(Http, update.Asset, path, progress, ct);

            progress = null;
            DownloadPercent = null;
            const string PREPARING = "Готовим установку…";
            Status = PREPARING;
            Changed?.Invoke();
            string? error = await _installer.InstallAsync(path, ct);
            if (Status == PREPARING)
            {
                Status = error ?? "Подтвердите установку в системном окне.";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Status = "Обновление отменено.";
        }
        // The banner and profile share one error boundary for download and installation.
        catch (Exception ex)
        {
            Status = "Ошибка обновления: " + ex.Message;
        }
        finally
        {
            progress = null;
            IsBusy = false;
            DownloadPercent = null;
            Changed?.Invoke();
        }
    }
}
