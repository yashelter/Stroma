namespace Stroma.App;

public partial class App : Application
{
    public App()
    {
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
