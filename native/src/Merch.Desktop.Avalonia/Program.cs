using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal static class Program
{
    private static Mutex? _editionMutex;

    [STAThread]
    public static void Main(string[] args)
    {
        if (OperatingSystem.IsWindows())
        {
            string mutexName = TemplateCatalog.CurrentEdition == Edition.Lite
                ? @"Local\ArknightsMerchNative-Lite-App"
                : @"Local\ArknightsMerchNative-Full-App";
            try { _editionMutex = new Mutex(false, mutexName); } catch { }
        }
        try
        {
            AppBuilder.Configure<MerchApp>()
                .UsePlatformDetect()
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            _editionMutex?.Dispose();
            _editionMutex = null;
        }
    }
}

public sealed class MerchApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var paths = PortablePaths.Resolve(desktop.Args ?? []);
            var assets = Path.Combine(AppContext.BaseDirectory, "assets");
            desktop.MainWindow = new MainWindow(assets, paths);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
