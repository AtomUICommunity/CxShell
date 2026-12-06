using System;
using Avalonia;
using AtomUI;
using AtomUI.Fonts.AlibabaSans;
using CxShell.Services;
using ReactiveUI.Avalonia;
using Velopack;

namespace CxShell;

internal class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build()
            .SetArgs(args)
            .Run();

        if (!CommandLineHandoffService.TryAcquireSingleInstanceOrForward(args, out var singleInstance))
            return;

        using (singleInstance)
        {
            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UseReactiveUI(builder => { })
            .UseAtomUIPlatformDetect()
            .With(new MacOSPlatformOptions
            {
                DisableSetProcessName = false
            })
            .WithAtomUIDefaultOptions()
            .UseAtomUI(App.ConfigureAtomUI)
            // AtomUI 6.3.2 ships the Alibaba fonts as their own package, so the
            // family is registered on the AppBuilder instead of the AtomUI builder.
            .WithFontAlibabaSans()
            .LogToTrace();
    }
}
