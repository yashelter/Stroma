using Stroma.Core.Updates;

namespace Stroma.App.Services;

public sealed class AppUpdateService
{
    public const string Repository = "yashelter/Stroma";
    private const string SkippedTagPref = "stroma_update_skipped_tag";
    private const string RETRY_AT = "stroma_update_retry";
    private const string AUTO_CHECK_AT = "stroma_update_auto";
    private const int CHECK_INTERVAL_HOURS = 4;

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

    public async Task CheckAsync(bool manual = false, CancellationToken ct = default)
    {
        if (IsChecking || IsBusy) { return; }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset retry = DateTimeOffset.FromUnixTimeSeconds(Preferences.Default.Get(RETRY_AT, 0L));
        if (retry > now)
        {
            if (manual)
            {
                Status = RetryMessage(retry);
                Changed?.Invoke();
            }
            return;
        }
        if (!manual && Preferences.Default.Get(AUTO_CHECK_AT, 0L) > now.ToUnixTimeSeconds())
        {
            return;
        }
        IsChecking = true;
        if (manual) { Status = "Проверяем обновления..."; }
        Changed?.Invoke();

        try
        {
            using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            AvailableUpdate? update = await UpdateChecker.CheckAsync(Http, Repository, CurrentVersion, cts.Token);
            if (update != null && !manual && Preferences.Default.Get(SkippedTagPref, "") == update.Tag)
            {
                update = null;
            }

            Preferences.Default.Set(AUTO_CHECK_AT, update == null ? now.AddHours(CHECK_INTERVAL_HOURS).ToUnixTimeSeconds() : 0L);
            Available = update;
            if (manual)
            {
                Status = update == null ? $"Установлена актуальная версия ({CurrentVersion})." : $"Доступна версия {update.Tag}.";
            }
        }
        catch (UpdateLimitException limit)
        {
            Preferences.Default.Set(RETRY_AT, limit.RetryAt.ToUnixTimeSeconds());
            if (manual)
            {
                Status = RetryMessage(limit.RetryAt);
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

    private static string RetryMessage(DateTimeOffset retry) =>
        $"GitHub временно ограничил проверку. Попробуйте после {retry.ToLocalTime():dd.MM HH:mm:ss}.";

    public void Dismiss()
    {
        if (Available != null) { Preferences.Default.Set(SkippedTagPref, Available.Tag); }
        Available = null;
        Status = "";
        Changed?.Invoke();
    }

    private ReleaseAsset? _downloaded;
    private static string UpdateFolder => Path.Combine(FileSystem.CacheDirectory, "updates");

    public bool ReadyToInstall => Available is { } update && _downloaded == update.Asset &&
        File.Exists(Path.Combine(UpdateFolder, update.Asset.Name));

    public async Task DownloadAndInstallAsync(CancellationToken ct = default)
    {
        AvailableUpdate? update = Available;
        if (update == null || IsBusy || IsChecking) { return; }

        string folder = UpdateFolder;
        string path = Path.Combine(folder, update.Asset.Name);
        bool ready = ReadyToInstall;
        IsBusy = true;
        const string OPENING = "Открываем установщик…";
        Status = ready ? OPENING : "Скачиваем обновление…";
        Changed?.Invoke();
        Progress<int>? progress = null;
        try
        {
            if (!ready)
            {
                _downloaded = null;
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
                _downloaded = update.Asset;
                Status = OPENING;
                Changed?.Invoke();
            }
            string? error = await _installer.InstallAsync(path, ct);
            Status = error ?? "Файл передан системному установщику.";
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
