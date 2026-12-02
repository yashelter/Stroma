namespace Stroma.App.Services;

public sealed class PlatformBridge : IPlatformBridge
{
    public async Task ShareBytesAsync(string fileName, byte[] bytes, string title, string? message = null)
    {
        string path = Path.Combine(FileSystem.CacheDirectory, fileName);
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
