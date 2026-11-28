using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Settings;

namespace Isla.Widgets.Launcher;

/// <summary>
/// The Launcher widget: a grid of pinned apps, folders and URLs.
/// It only shows in the expanded island, never in the collapsed pill.
/// </summary>
public sealed class LauncherWidgetViewModel : ObservableObject, IWidget
{
    private readonly IProcessLauncher launcher;

    /// <param name="targetExists">Injected so tests don't depend on real files.
    /// The app passes <c>t =&gt; File.Exists(t) || Directory.Exists(t)</c>.</param>
    public LauncherWidgetViewModel(IReadOnlyList<LauncherItem> items, IProcessLauncher launcher, Func<string, bool> targetExists)
    {
        this.launcher = launcher;
        Entries = new ObservableCollection<LauncherEntryViewModel>(
            items.Select(i => new LauncherEntryViewModel(i, IsUrl(i.Target) || targetExists(i.Target))));

        // RelayCommand wraps a method as an ICommand, which is what WPF buttons bind to.
        LaunchCommand = new RelayCommand<LauncherEntryViewModel>(Launch);
    }

    public string Id => "launcher";
    public string Title => "Launcher";
    public int Priority => WidgetPriority.Never;
    public bool IsActive => false;

    public ObservableCollection<LauncherEntryViewModel> Entries { get; }

    public IRelayCommand<LauncherEntryViewModel> LaunchCommand { get; }

    private string? statusText;
    /// <summary>A short error message shown under the grid, e.g. "Couldn't open X".</summary>
    public string? StatusText { get => statusText; private set => SetProperty(ref statusText, value); }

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

    private static bool IsUrl(string target) =>
        Uri.TryCreate(target, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
