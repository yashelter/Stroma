using Stroma.App.Services;

namespace Stroma.App;

public partial class App : Application
{
    internal AppUpdateService Updates { get; }

    public App(AppUpdateService updates)
    {
        Updates = updates;
        InitializeComponent();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        Window window = new(new MainPage()) { Title = "Stroma" };
#if WINDOWS
        window.Width = 390;
        window.Height = 844;
#endif
        return window;
    }
}
