using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace RojoManager;

public sealed class App : Application
{
    MainWindow? _main;
    readonly TaskCompletionSource _ready = new();

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            e.Handled = true;
            try { File.AppendAllText(Path.Combine(Settings.Folder, "errors.log"), $"{DateTime.Now:s} {e.Exception}\n\n"); } catch (IOException) { }
            _ = Prompt.TellAsync(_main, "Something went wrong", e.Exception.Message);
        };
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        Dispatcher.UIThread.Post(async () =>
        {
            if (Program.NotResponding)
            {
                await Prompt.TellAsync(null, "Rojo Manager isn't responding", "It is already running but doesn't answer. End it, then try again.");
                desktop.Shutdown();
                return;
            }
            var args = desktop.Args ?? [];
            if (args.FirstOrDefault() is "install" or "uninstall")
            {
                await (args[0] == "install" ? InstallAsync() : UninstallAsync());
                desktop.Shutdown();
                return;
            }
            await StartAsync(args, desktop);
        });
    }

    async Task StartAsync(string[] args, IClassicDesktopStyleApplicationLifetime desktop)
    {
        var greeted = false;
        async Task GreetAsync()
        {
            if (greeted) return;
            greeted = true;
            if (!Toolchain.HasRojo) await OfferRojoAsync();
        }

        _ = Program.ListenAsync(async later =>
        {
            if (later is ["quit"])
            {
                if (_main is null) desktop.Shutdown();
                else await _main.QuitAsync();
                return;
            }
            if (later is [Integration.Background]) return;
            await _ready.Task; // the question about installing Rojo may still be open
            Dispatcher.UIThread.Post(async () =>
            {
                await GreetAsync();
                _main!.ShowAndActivate();
                await _main.HandleAsync(later);
            });
        });
        var background = args is [Integration.Background];
        if (!background) await GreetAsync();
        _main = new MainWindow();
        _ready.SetResult();
        if (background) return;
        _main.ShowAndActivate();
        await _main.FinishSetupAsync();
        await _main.HandleAsync(args);
    }

    static async Task InstallAsync()
    {
        var isUpdate = LinuxInstaller.IsInstalled;
        if (LinuxInstaller.InstalledVersion is { } installed)
        {
            if (installed == Program.Version)
            {
                if (await Prompt.AskAsync(null, "Rojo Manager is already installed", "Do you want to uninstall it?")) await RemoveAsync();
                return;
            }
            if (installed > Program.Version)
            {
                await Prompt.TellAsync(null, "A newer version is already installed", $"You have version {installed}, and this is {Program.Version}. To go back to it, uninstall the newer one first.");
                return;
            }
        }
        if (await Prompt.AskInstallAsync(LinuxInstaller.DefaultLocation,
                new(!isUpdate || Integration.InMenu, Integration.AtStartup, Settings.Load().CloseToTray), isUpdate) is not { } choice) return;
        try
        {
            var exe = await Task.Run(() => LinuxInstaller.Install(choice.Location, choice.Options));
            if (choice.Open) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })?.Dispose();
            else await Prompt.TellAsync(null, "Rojo Manager is installed", "It's in your applications menu. Right-click entries appear once the file manager is reopened.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Prompt.TellAsync(null, "Couldn't install Rojo Manager", e.Message); }
    }

    static async Task UninstallAsync()
    {
        if (await Prompt.ChooseAsync(null, "Uninstall Rojo Manager?", Prompt.UninstallText, "Uninstall") == 0) await RemoveAsync();
    }

    static async Task RemoveAsync()
    {
        try
        {
            await Task.Run(LinuxInstaller.Uninstall);
            await Prompt.TellAsync(null, "Rojo Manager was removed", "Your project list is kept in the .rojo-manager folder in your home folder.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Prompt.TellAsync(null, "Couldn't uninstall Rojo Manager", e.Message); }
    }

    static async Task OfferRojoAsync()
    {
        var what = Toolchain.Rokit is null
            ? "Rojo Manager needs Rojo to serve projects. This installs Rojo and Rokit, the tool that manages its versions, from their official GitHub releases, and adds Rokit to your PATH."
            : "Rojo Manager needs Rojo to serve projects. Rokit is already here, so it will install the newest Rojo from its official GitHub releases.";
        if (await Prompt.ChooseAsync(null, "Rojo isn't installed. Install it?", what, "Install") == 0)
            await Prompt.WorkAsync(null, "Installing Rojo", Toolchain.InstallRojoAsync);
    }
}
