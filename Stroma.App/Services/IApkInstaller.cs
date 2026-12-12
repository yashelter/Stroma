namespace Stroma.App.Services;

public interface IApkInstaller
{
    /// <summary>Starts installation of a downloaded APK. Returns an error message, or null on success.</summary>
    Task<string?> InstallAsync(string apkPath, CancellationToken ct = default);
}
