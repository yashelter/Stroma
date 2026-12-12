namespace Stroma.App;

public partial class MainPage : ContentPage
{
    internal event Action? BackRequested;

    public MainPage()
    {
        InitializeComponent();
    }

    protected override bool OnBackButtonPressed()
    {
        if (BackRequested == null)
        {
            return base.OnBackButtonPressed();
        }
        BackRequested.Invoke();
        return true;
    }
}
