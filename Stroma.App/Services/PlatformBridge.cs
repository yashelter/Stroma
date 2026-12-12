namespace Stroma.App.Services;

public sealed class PlatformBridge : IPlatformBridge
{
    private const int EXPORT_RETENTION_DAYS = 7;

    public async Task ShareBytesAsync(string fileName, byte[] bytes, string title, string? message = null)
    {
        DirectoryInfo exports = Directory.CreateDirectory(Path.Combine(FileSystem.CacheDirectory, "exports"));
        DateTime cutoff = DateTime.UtcNow.AddDays(-EXPORT_RETENTION_DAYS);
        foreach (FileInfo file in exports.EnumerateFiles())
        {
            if (file.LastWriteTimeUtc < cutoff)
            {
                try
                {
                    file.Delete();
                }
                catch (IOException)
                {
                    // A share target may still hold the previous export open.
                }
            }
        }
        string path = Path.Combine(exports.FullName, Path.GetFileName(fileName));
        await File.WriteAllBytesAsync(path, bytes);
        await Share.Default.RequestAsync(new ShareFileRequest
        {
            Title = title,
            File = new ShareFile(path)
        });
    }

    public async Task CopyToClipboardAsync(string text)
    {
        await Clipboard.Default.SetTextAsync(text);
    }

    public async Task OpenUrlAsync(string url)
    {
        await Launcher.Default.OpenAsync(url);
    }

    public async Task<string?> PickTextFileAsync()
    {
        FileResult? result = await FilePicker.Default.PickAsync(new PickOptions
        {
            PickerTitle = "Выберите JSON-файл"
        });
        if (result == null) { return null; }
        using Stream stream = await result.OpenReadAsync();
        using StreamReader reader = new(stream);
        return await reader.ReadToEndAsync();
    }

    public string GetSystemTheme()
    {
        AppTheme theme = Microsoft.Maui.Controls.Application.Current?.RequestedTheme ?? AppTheme.Light;
        return theme == AppTheme.Dark ? "dark" : "light";
    }
}
