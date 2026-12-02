namespace Stroma.App.Services;

public interface IRestTimerService : IDisposable
{
    bool IsRunning { get; }
    bool IsPaused { get; }
    int RemainingSeconds { get; }
    string FormattedRemaining { get; }

    event Action? Changed;
    event Action? Completed;

    void Start(int seconds);
    void AddSeconds(int seconds);
    void Pause();
    void Resume();
    void Skip();
}
