namespace Stroma.App.Services;

public interface IPlatformBridge
{
    Task ShareBytesAsync(string fileName, byte[] bytes, string title, string? message = null);
    Task CopyToClipboardAsync(string text);
    Task OpenUrlAsync(string url);
    Task<string?> PickTextFileAsync();
    string GetSystemTheme();
}
