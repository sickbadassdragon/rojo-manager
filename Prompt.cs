using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;

namespace RojoManager;

/// <summary>Small question windows.</summary>
static class Prompt
{
    public const string UninstallText = "This stops its servers and removes it with its right-click entries. Your projects, your project list and Rojo itself stay.";

    static readonly Lazy<WindowIcon> AppIcon = new(() => new WindowIcon(AssetLoader.Open(new Uri("avares://RojoManager/Assets/rojo.ico"))));
    public static WindowIcon Icon => AppIcon.Value;

    static TextBlock Words(string text, double opacity = 1) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = opacity };

    static (Window Window, StackPanel Body, TextBlock Text) Create(string title, string text)
    {
        var words = Words(text, .85);
        words.Margin = new Thickness(0, 8, 0, 14);
        var body = new StackPanel { Margin = new Thickness(20), Width = 380 };
        var heading = Words(title);
        heading.FontSize = 18;
        heading.FontWeight = FontWeight.SemiBold;
        body.Children.Add(heading);
        body.Children.Add(words);
        var window = new Window
        {
            Title = "Rojo Manager", Icon = Icon, Content = body, SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false, CanMinimize = false, CanMaximize = false,
        };
        return (window, body, words);
    }

    /// <summary>Shows the window over its owner, or by itself while there is no main window yet.</summary>
    static Task ShowAsync(Window window, Window? owner)
    {
        if (owner is { IsVisible: true })
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.ShowInTaskbar = false;
            return window.ShowDialog(owner);
        }
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        window.Activate();
        return closed.Task;
    }

    static StackPanel ButtonRow() => new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };

    static Button AddButton(Panel row, string text, Action click, bool isDefault = false, bool isCancel = false)
    {
        var b = new Button { Content = text, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = isDefault, IsCancel = isCancel };
        if (isDefault) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        row.Children.Add(b);
        return b;
    }

    public static Task TellAsync(Window? owner, string title, string text)
    {
        var (window, body, _) = Create(title, text);
        var row = ButtonRow();
        AddButton(row, "OK", window.Close, isDefault: true, isCancel: true);
        body.Children.Add(row);
        return ShowAsync(window, owner);
    }

    /// <summary>Returns the index of the button pressed, or -1 for Cancel, Esc and closing. The first choice is the default.</summary>
    public static Task<int> ChooseAsync(Window? owner, string title, string text, params string[] choices) => ChooseAsync(owner, title, text, choices, "Cancel");

    /// <summary>A yes or no question where Enter means no.</summary>
    public static async Task<bool> AskAsync(Window? owner, string title, string text) => await ChooseAsync(owner, title, text, ["Yes"], "No", cancelIsDefault: true) == 0;

    static async Task<int> ChooseAsync(Window? owner, string title, string text, string[] choices, string cancel, bool cancelIsDefault = false)
    {
        var (window, body, _) = Create(title, text);
        var row = ButtonRow();
        var result = -1;
        for (var i = 0; i < choices.Length; i++)
        {
            var index = i;
            AddButton(row, choices[i], () => { result = index; window.Close(); }, isDefault: i == 0 && !cancelIsDefault);
        }
        AddButton(row, cancel, window.Close, isDefault: cancelIsDefault, isCancel: true);
        body.Children.Add(row);
        await ShowAsync(window, owner);
        return result;
    }

    /// <summary>Returns true for Open, which leads to the browser, as its icon says.</summary>
    public static async Task<bool> TellNewVersionAsync(Window owner, string text)
    {
        var (window, body, _) = Create("A newer version of Rojo Manager is available on GitHub", text);
        var result = false;
        var row = ButtonRow();
        var open = AddButton(row, "Open", () => { result = true; window.Close(); }, isDefault: true);
        AddButton(row, "Ignore", window.Close, isCancel: true);
        var arrow = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M5,1.5 H2.5 A1,1 0 0 0 1.5,2.5 V9.5 A1,1 0 0 0 2.5,10.5 H9.5 A1,1 0 0 0 10.5,9.5 V7 M7,1.5 H10.5 V5 M10.5,1.5 L5.5,6.5"),
            StrokeThickness = 1.2, Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center,
        };
        arrow.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, open.GetObservable(Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty));
        open.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = "Open" }, arrow } };
        AutomationProperties.SetName(open, "Open");
        AutomationProperties.SetHelpText(open, "Opens GitHub in your browser");
        ToolTip.SetTip(open, "Opens GitHub in your browser");
        body.Children.Add(row);
        await ShowAsync(window, owner);
        return result;
    }

    /// <summary>Shows a job's progress until it finishes. Returns false if it was cancelled or failed, after saying why.</summary>
    public static async Task<bool> WorkAsync(Window? owner, string title, Func<IProgress<string>, CancellationToken, Task> work)
    {
        var (window, body, status) = Create(title, "Starting");
        body.Children.Add(new ProgressBar { IsIndeterminate = true });
        var row = ButtonRow();
        using var stop = new CancellationTokenSource();
        Button cancel = null!;
        cancel = AddButton(row, "Cancel", () => { cancel.IsEnabled = false; stop.Cancel(); }, isCancel: true);
        body.Children.Add(row);

        var done = false;
        window.Closing += (_, e) => { if (!done) { e.Cancel = true; stop.Cancel(); } };
        var shown = ShowAsync(window, owner);
        Exception? failure = null;
        try { await work(new Progress<string>(text => status.Text = text), stop.Token); }
        catch (Exception e) when (GitHub.IsExpected(e) || e is OperationCanceledException) { failure = e; }
        done = true;
        window.Close();
        await shown;
        if (failure is not null && !stop.IsCancellationRequested) await TellAsync(owner, $"{title} failed", GitHub.Explain(failure));
        return failure is null;
    }

    public static async Task<int?> AskPortAsync(Window? owner, string projectName, int recommended, Func<int, string?> usedBy)
    {
        var (window, body, _) = Create("Serve on another port", $"Which port should {projectName} use?");
        var box = new TextBox { MaxLength = 5, FontSize = 16, PlaceholderText = $"{recommended} (recommended)" };
        AutomationProperties.SetName(box, "Port");
        AutomationProperties.SetHelpText(box, $"Recommended: {recommended}");
        var hint = Words("", .75);
        hint.Margin = new Thickness(0, 8, 0, 0);

        int? Parse() => string.IsNullOrWhiteSpace(box.Text) ? recommended : int.TryParse(box.Text.Trim(), out var p) && p is >= 1 and <= 65535 ? p : null;
        int? result = null;
        var row = ButtonRow();
        var ok = AddButton(row, "Serve", () => { result = Parse(); window.Close(); }, isDefault: true);
        AddButton(row, "Cancel", window.Close, isCancel: true);
        body.Children.Add(box);
        body.Children.Add(hint);
        body.Children.Add(row);

        void Check()
        {
            var port = Parse();
            ok.IsEnabled = port is not null;
            hint.Text = string.IsNullOrWhiteSpace(box.Text) ? $"Leave this empty to use {recommended}."
                : port is null ? "Enter a number from 1 to 65535."
                : usedBy(port.Value) is { } who ? $"In use by {who}."
                : "This port is free.";
        }
        box.TextChanged += (_, _) => Check();
        window.Opened += (_, _) => box.Focus();
        Check();
        await ShowAsync(window, owner);
        return result;
    }

    public static async Task<(string Parent, string Name)?> AskNewProjectAsync(Window owner, string location)
    {
        var (window, body, _) = Create("New project", "The first sync won't change your place. After that, scripts you add under src go into the matching service.");
        var name = new TextBox();
        AutomationProperties.SetName(name, "Project name");
        var parent = new TextBox { Text = location };
        AutomationProperties.SetName(parent, "Location");
        var browse = new Button { Content = "Browse", Margin = new Thickness(8, 0, 0, 0) };
        var place = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        place.Children.Add(browse);
        place.Children.Add(parent);
        var hint = Words("", .75);
        hint.Margin = new Thickness(0, 8, 0, 0);
        hint.MinHeight = 34;

        (string, string)? result = null;
        string Parent() => (parent.Text ?? "").Trim();
        string Name() => (name.Text ?? "").Trim();
        var row = ButtonRow();
        var ok = AddButton(row, "Create and serve", () => { result = (Parent(), Name()); window.Close(); }, isDefault: true);
        AddButton(row, "Cancel", window.Close, isCancel: true);
        var nameLabel = Words("Name");
        nameLabel.Margin = new Thickness(0, 0, 0, 4);
        var placeLabel = Words("Location");
        placeLabel.Margin = new Thickness(0, 12, 0, 4);
        foreach (var part in new Control[] { nameLabel, name, placeLabel, place, hint, row }) body.Children.Add(part);

        void Check()
        {
            var n = Name();
            var bad = n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || n.EndsWith('.');
            var folder = bad || n.Length == 0 ? null : Path.Combine(Parent(), n);
            var problem = n.Length == 0 ? "Enter a name." : bad ? "That name can't be used for a folder."
                : !Directory.Exists(Parent()) ? "That location doesn't exist."
                : File.Exists(Path.Combine(folder!, "default.project.json")) ? "There is already a Rojo project there." : null;
            ok.IsEnabled = problem is null;
            hint.Text = problem ?? (Directory.Exists(folder) ? $"Sets up Rojo in the existing folder {folder}" : $"Creates {folder}");
        }
        name.TextChanged += (_, _) => Check();
        parent.TextChanged += (_, _) => Check();
        browse.Click += async (_, _) => { if (await PickFolderAsync(window, "Where should the project folder go?", Parent()) is { } chosen) parent.Text = chosen; };
        window.Opened += (_, _) => name.Focus();
        Check();
        await ShowAsync(window, owner);
        return result;
    }

    static CheckBox Option(string text, bool on) => new() { Content = Words(text), IsChecked = on, [AutomationProperties.NameProperty] = text };

    /// <summary>What Settings, the first start and the installers offer.</summary>
    public sealed record Options(bool Menu, bool Startup, bool CloseToTray);

    /// <summary>Returns what reads the choices.</summary>
    static Func<Options> AddOptions(Panel body, Options now)
    {
        body.Width = 440; // keeps each option on one line
        var inMenu = Option("Add \u201cServe with Rojo\u201d to the folder right-click menu", now.Menu);
        var atStartup = Option($"Start Rojo Manager in the background when {(OperatingSystem.IsWindows() ? "Windows starts" : "you log in")}", now.Startup);
        var inTray = Option("Keep running in the system tray when the window is closed", now.CloseToTray);
        body.Children.Add(inMenu);
        if (Integration.MenuHint is { } note)
        {
            var hint = Words(note, .75);
            hint.FontSize = 12;
            hint.Margin = new Thickness(28, 0, 0, 6);
            body.Children.Add(hint);
        }
        body.Children.Add(atStartup);
        body.Children.Add(inTray);
        return () => new Options(inMenu.IsChecked == true, atStartup.IsChecked == true, inTray.IsChecked == true);
    }

    /// <summary>Null if nothing should change. Uninstall is only offered where it can be done.</summary>
    public static async Task<(Options? Chosen, bool Uninstall)> AskOptionsAsync(Window owner, string title, string? text, Options now, string accept, bool canUninstall)
    {
        var (window, body, _) = Create(title, text ?? $"Rojo Manager version {Program.Version}. Not affiliated with Rojo");
        var read = AddOptions(body, now);
        (Options?, bool) result = (null, false);
        var row = ButtonRow();
        AddButton(row, accept, () => { result = (read(), false); window.Close(); }, isDefault: true);
        AddButton(row, "Cancel", window.Close, isCancel: true);
        var line = new Panel { Children = { row } };
        if (canUninstall)
        {
            var left = ButtonRow();
            left.HorizontalAlignment = HorizontalAlignment.Left;
            AddButton(left, "Uninstall", () => { result = (null, true); window.Close(); });
            line.Children.Add(left);
        }
        body.Children.Add(line);
        await ShowAsync(window, owner);
        return result;
    }

    public static async Task<(string Location, Options Options, bool Open)?> AskInstallAsync(string location, Options now, bool isUpdate)
    {
        var (window, body, _) = Create(isUpdate ? "Update Rojo Manager" : "Install Rojo Manager",
            isUpdate ? $"This replaces the installed version with {Program.Version}." : "It's installed for you only, so it doesn't need an administrator password.");
        window.Title = "Rojo Manager Setup";
        var label = Words("Location");
        label.Margin = new Thickness(0, 0, 0, 4);
        var place = new TextBox { Text = location };
        AutomationProperties.SetName(place, "Location");
        var browse = new Button { Content = "Browse", Margin = new Thickness(8, 0, 0, 0) };
        var line = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        line.Children.Add(browse);
        line.Children.Add(place);
        var hint = Words("", .75);
        hint.Margin = new Thickness(0, 4, 0, 10);
        if (!isUpdate) foreach (var part in new Control[] { label, line, hint }) body.Children.Add(part);
        var read = AddOptions(body, now);
        var open = Option("Open Rojo Manager after installing", true);
        body.Children.Add(open);

        (string, Options, bool)? result = null;
        string Location() => (place.Text ?? "").Trim();
        var row = ButtonRow();
        var ok = AddButton(row, isUpdate ? "Update" : "Install", () => { result = (Location(), read(), open.IsChecked == true); window.Close(); }, isDefault: true);
        AddButton(row, "Cancel", window.Close, isCancel: true);
        body.Children.Add(row);
        void Check()
        {
            hint.Text = LinuxInstaller.Problem(Location());
            hint.IsVisible = hint.Text is not null;
            ok.IsEnabled = hint.Text is null;
        }
        place.TextChanged += (_, _) => Check();
        browse.Click += async (_, _) => { if (await PickFolderAsync(window, "Where should Rojo Manager be installed?", Location()) is { } chosen) place.Text = Path.Combine(chosen, "rojo-manager"); };
        Check();
        await ShowAsync(window, null);
        return result;
    }

    public static async Task<string?> PickProjectAsync(Window? owner, IReadOnlyList<string> files)
    {
        var (window, body, _) = Create("Which project?", $"{Path.GetDirectoryName(files[0])} has no default.project.json, but it has these:");
        var list = new ListBox { MaxHeight = 260, ItemsSource = files.Select(Path.GetFileName).ToList(), SelectedIndex = 0 };
        string? result = null;
        void Accept() { if (list.SelectedIndex >= 0) { result = files[list.SelectedIndex]; window.Close(); } }
        list.DoubleTapped += (_, _) => Accept();
        var row = ButtonRow();
        AddButton(row, "Serve", Accept, isDefault: true);
        AddButton(row, "Cancel", window.Close, isCancel: true);
        body.Children.Add(list);
        body.Children.Add(row);
        await ShowAsync(window, owner);
        return result;
    }

    public static async Task<string?> PickFolderAsync(Window owner, string title, string? start = null)
    {
        var storage = owner.StorageProvider;
        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            SuggestedStartLocation = start is not null && Directory.Exists(start) ? await storage.TryGetFolderFromPathAsync(start) : null,
        });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }
}
