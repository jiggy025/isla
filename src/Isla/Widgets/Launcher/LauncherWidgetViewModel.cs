using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Settings;

namespace Isla.Widgets.Launcher;

/// <summary>
/// The Launcher widget: a grid of pinned apps, folders and URLs.
/// It only shows in the expanded island, never in the collapsed pill.
/// Items can be added (drag-drop or "+") and removed; every change raises
/// <see cref="ItemsChanged"/> so App can save settings.json right away.
/// </summary>
public sealed class LauncherWidgetViewModel : ObservableObject, IWidget, IFileDropTarget
{
    private readonly IProcessLauncher launcher;
    private readonly Func<string, bool> targetExists;
    private readonly Func<string, bool> isDirectory;
    private readonly Func<string, ImageSource?> iconFor;

    /// <param name="targetExists">Injected so tests don't depend on real files.
    /// The app passes <c>t =&gt; File.Exists(t) || Directory.Exists(t)</c>.</param>
    /// <param name="isDirectory">Defaults to <see cref="Directory.Exists"/>; used for naming.</param>
    /// <param name="iconFor">Gets an icon for a newly added item; defaults to none.</param>
    public LauncherWidgetViewModel(
        IReadOnlyList<LauncherItem> items,
        IProcessLauncher launcher,
        Func<string, bool> targetExists,
        Func<string, bool>? isDirectory = null,
        Func<string, ImageSource?>? iconFor = null)
    {
        this.launcher = launcher;
        this.targetExists = targetExists;
        this.isDirectory = isDirectory ?? Directory.Exists;
        this.iconFor = iconFor ?? (_ => null);

        Entries = new ObservableCollection<LauncherEntryViewModel>(items.Select(CreateEntry));

        // RelayCommand wraps a method as an ICommand, which is what WPF buttons
        // and menu items bind to. The optional second argument is "CanExecute":
        // when it returns false, WPF greys the menu item out automatically.
        LaunchCommand = new RelayCommand<LauncherEntryViewModel>(Launch);
        RemoveCommand = new RelayCommand<LauncherEntryViewModel>(Remove);
        OpenLocationCommand = new RelayCommand<LauncherEntryViewModel>(
            OpenLocation, e => e is not null && !IsUrl(e.Target));
    }

    public string Id => "launcher";
    public string Title => "Launcher";
    public int Priority => WidgetPriority.Never;
    public bool IsActive => false;

    public ObservableCollection<LauncherEntryViewModel> Entries { get; }

    /// <summary>The current items, in order, ready to be saved.</summary>
    public IReadOnlyList<LauncherItem> Items => Entries.Select(e => e.Item).ToList();

    /// <summary>Raised after items were added or removed.</summary>
    public event EventHandler? ItemsChanged;

    public IRelayCommand<LauncherEntryViewModel> LaunchCommand { get; }
    public IRelayCommand<LauncherEntryViewModel> RemoveCommand { get; }
    public IRelayCommand<LauncherEntryViewModel> OpenLocationCommand { get; }

    private string? statusText;
    /// <summary>A short error message shown under the grid, e.g. "Couldn't open X".</summary>
    public string? StatusText { get => statusText; private set => SetProperty(ref statusText, value); }

    public int AddPaths(IReadOnlyList<string> paths)
    {
        var added = 0;
        foreach (var raw in paths)
        {
            var target = raw.Trim();
            if (target.Length == 0 || Contains(target) || !(IsUrl(target) || targetExists(target)))
            {
                continue;
            }

            Entries.Add(CreateEntry(new LauncherItem { Name = NameFor(target), Target = target }));
            added++;
        }

        if (added > 0)
        {
            StatusText = null;
            ItemsChanged?.Invoke(this, EventArgs.Empty);
        }
        return added;
    }

    private LauncherEntryViewModel CreateEntry(LauncherItem item) =>
        new(item, IsUrl(item.Target) || targetExists(item.Target)) { Icon = iconFor(item.Target) };

    private bool Contains(string target)
    {
        foreach (var e in Entries)
        {
            if (string.Equals(e.Target, target, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private string NameFor(string target)
    {
        if (IsUrl(target))
        {
            var host = new Uri(target).Host;
            return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
        }

        var trimmed = target.TrimEnd('\\', '/');
        if (isDirectory(target))
        {
            // Folder names can contain dots ("My.App"), so keep the whole name.
            // A drive root like "D:\" has no name part: show "D:" instead.
            var name = Path.GetFileName(trimmed);
            return name.Length > 0 ? name : trimmed;
        }
        return Path.GetFileNameWithoutExtension(trimmed);
    }

    private void Launch(LauncherEntryViewModel? entry)
    {
        if (entry is null || !entry.IsAvailable)
        {
            return;
        }

        try
        {
            launcher.Start(entry.Item.Target, entry.Item.Arguments);
            StatusText = null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // "when" is an exception filter: only these two types are caught here.
            StatusText = $"Couldn't open {entry.Name}";
        }
    }

    private void Remove(LauncherEntryViewModel? entry)
    {
        if (entry is not null && Entries.Remove(entry))
        {
            ItemsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OpenLocation(LauncherEntryViewModel? entry)
    {
        if (entry is null || IsUrl(entry.Target))
        {
            return;
        }

        try
        {
            // "/select," opens the parent folder with the item highlighted.
            launcher.Start("explorer.exe", $"/select,\"{entry.Target}\"");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            StatusText = $"Couldn't open the location of {entry.Name}";
        }
    }

    private static bool IsUrl(string target) =>
        Uri.TryCreate(target, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
