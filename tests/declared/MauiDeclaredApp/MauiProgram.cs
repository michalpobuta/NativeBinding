namespace MauiDeclaredApp;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp() => MauiApp.CreateBuilder().UseMauiApp<App>().Build();
}

public class App : Application
{
    protected override Window CreateWindow(IActivationState? state) =>
        new Window(new ContentPage { Content = new Label { Text = "MAUI + declared Swift packages", HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center } });
}
