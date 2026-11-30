using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Settings;
using Isla.Widgets.Launcher;

namespace Isla.Widgets.Shelf;

/// <summary>One file or folder currently stashed on the File Drop Shelf.</summary>
public sealed class ShelfItemViewModel : ObservableObject
{
    public ShelfItemViewModel(string filePath, string name, string subtitle, bool isDirectory, ImageSource? icon)
    {
        FilePath = filePath;
        Name = name;
        Subtitle = subtitle;
        IsDirectory = isDirectory;
        Icon = icon;
    }

    public string FilePath { get; }
    public string Name { get; }
    public string Subtitle { get; }
    public bool IsDirectory { get; }
    public ImageSource? Icon { get; }
}

/// <summary>
/// Flagship File Drop Shelf widget: drag files or folders onto the notch/pill to stash them,
/// then drag one item or all items back out into email, chat, browsers, or Explorer.
/// </summary>
public sealed class FileDropShelfWidgetViewModel : ObservableObject, IWidget, IFileDropTarget
{
    public const int MaxItems = 24;

    private readonly IShelfStore store;
    private readonly IProcessLauncher launcher;
    private readonly Func<string, bool> targetExists;
    private readonly Func<string, bool> isDirectory;
    private readonly Func<string, long?> fileSizeBytes;
    private readonly Func<string, ImageSource?> iconFor;
    private readonly Action<string> copyText;

    public FileDropShelfWidgetViewModel(
        IShelfStore store,
        IProcessLauncher launcher,
        Func<string, bool> targetExists,
        Func<string, bool>? isDirectory = null,
        Func<string, long?>? fileSizeBytes = null,
        Func<string, ImageSource?>? iconFor = null,
        Action<string>? copyText = null)
    {
        this.store = store;
        this.launcher = launcher;
        this.targetExists = targetExists;
        this.isDirectory = isDirectory ?? Directory.Exists;
        this.fileSizeBytes = fileSizeBytes ?? DefaultFileSizeBytes;
        this.iconFor = iconFor ?? (_ => null);
        this.copyText = copyText ?? (_ => { });

        Items = [];
        foreach (var saved in store.Load())
        {
            var trimmed = saved.Trim();
            if (trimmed.Length == 0 || IsUrl(trimmed) || !targetExists(trimmed) || Contains(trimmed))
            {
                continue;
            }
            if (Items.Count >= MaxItems)
            {
                break;
            }
            Items.Add(CreateItem(trimmed));
        }

        OpenCommand = new RelayCommand<ShelfItemViewModel>(Open);
        OpenLocationCommand = new RelayCommand<ShelfItemViewModel>(OpenLocation);
        CopyPathCommand = new RelayCommand<ShelfItemViewModel>(CopyPath);
        RemoveCommand = new RelayCommand<ShelfItemViewModel>(Remove);
        ClearCommand = new RelayCommand(Clear, () => HasItems);
    }

    public string Id => WidgetIds.Shelf;
    public string Title => "Drop Shelf";
    public int Priority => WidgetPriority.Never;
    public bool IsActive => false;
    public int DropPriority => 100;

    public ObservableCollection<ShelfItemViewModel> Items { get; }

    public bool IsEmpty => Items.Count == 0;
    public bool HasItems => Items.Count > 0;

    public string SummaryText => Items.Count switch
    {
        0 => "Drop files onto the notch to stash them here",
        1 => "1 item stashed · drag out to any app",
        _ => $"{Items.Count} items stashed · drag out to any app",
    };

    private string? statusText;
    public string? StatusText { get => statusText; private set => SetProperty(ref statusText, value); }

    public IRelayCommand<ShelfItemViewModel> OpenCommand { get; }
    public IRelayCommand<ShelfItemViewModel> OpenLocationCommand { get; }
    public IRelayCommand<ShelfItemViewModel> CopyPathCommand { get; }
    public IRelayCommand<ShelfItemViewModel> RemoveCommand { get; }
    public IRelayCommand ClearCommand { get; }

    public bool CanAccept(IReadOnlyList<string> paths)
    {
        foreach (var raw in paths)
        {
            var trimmed = (raw ?? "").Trim();
            if (trimmed.Length > 0 && !IsUrl(trimmed))
            {
                return true;
            }
        }
        return false;
    }

    public int AddPaths(IReadOnlyList<string> paths)
    {
        var added = 0;
        foreach (var raw in paths)
        {
            if (Items.Count >= MaxItems)
            {
                break;
            }

            var target = (raw ?? "").Trim();
            if (target.Length == 0 || IsUrl(target) || Contains(target) || !targetExists(target))
            {
                continue;
            }

            Items.Add(CreateItem(target));
            added++;
        }

        if (added > 0)
        {
            StatusText = null;
            PersistAndNotify();
        }
        return added;
    }

    /// <summary>
    /// Returns the existing file/folder paths to attach to a Windows <c>FileDrop</c> drag-out operation.
    /// Pass a specific item to drag one tile, or <c>null</c> to drag every stashed item together.
    /// </summary>
    public string[] DragOutPaths(ShelfItemViewModel? singleItem)
    {
        if (singleItem is not null)
        {
            return targetExists(singleItem.FilePath) ? [singleItem.FilePath] : [];
        }

        return Items
            .Select(i => i.FilePath)
            .Where(targetExists)
            .ToArray();
    }

    private ShelfItemViewModel CreateItem(string path)
    {
        var dir = isDirectory(path);
        var trimmed = path.TrimEnd('\\', '/');
        var name = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(name))
        {
            name = trimmed;
        }

        var subtitle = dir ? "Folder" : FormatBytes(fileSizeBytes(path));
        return new ShelfItemViewModel(path, name, subtitle, dir, iconFor(path));
    }

    private bool Contains(string path) =>
        Items.Any(i => string.Equals(i.FilePath, path, StringComparison.OrdinalIgnoreCase));

    private void Open(ShelfItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        try
        {
            launcher.Start(item.FilePath, null);
            StatusText = null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            StatusText = $"Couldn't open {item.Name}";
        }
    }

    private void OpenLocation(ShelfItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        try
        {
            launcher.Start("explorer.exe", $"/select,\"{item.FilePath}\"");
            StatusText = null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            StatusText = $"Couldn't reveal {item.Name}";
        }
    }

    private void CopyPath(ShelfItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        try
        {
            copyText(item.FilePath);
            StatusText = $"Copied path: {item.Name}";
        }
        catch (Exception)
        {
            StatusText = "Couldn't copy path";
        }
    }

    private void Remove(ShelfItemViewModel? item)
    {
        if (item is not null && Items.Remove(item))
        {
            StatusText = null;
            PersistAndNotify();
        }
    }

    private void Clear()
    {
        if (Items.Count == 0)
        {
            return;
        }
        Items.Clear();
        StatusText = null;
        PersistAndNotify();
    }

    private void PersistAndNotify()
    {
        store.Save(Items.Select(i => i.FilePath).ToList());
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(SummaryText));
        ClearCommand.NotifyCanExecuteChanged();
    }

    private static long? DefaultFileSizeBytes(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string FormatBytes(long? bytes)
    {
        if (bytes is not { } value || value < 0)
        {
            return "File";
        }
        if (value < 1024)
        {
            return $"{value} B";
        }
        double kb = value / 1024.0;
        if (kb < 1024.0)
        {
            return $"{kb.ToString("0.#", CultureInfo.InvariantCulture)} KB";
        }
        double mb = kb / 1024.0;
        if (mb < 1024.0)
        {
            return $"{mb.ToString("0.#", CultureInfo.InvariantCulture)} MB";
        }
        double gb = mb / 1024.0;
        return $"{gb.ToString("0.##", CultureInfo.InvariantCulture)} GB";
    }

    private static bool IsUrl(string target) =>
        Uri.TryCreate(target, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
