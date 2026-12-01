using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Widgets.ClockBattery;

namespace Isla.Widgets.Clipboard;

/// <summary>
/// Clipboard history. The list is always: pinned items first, then the rest
/// newest first. Unpinned history lives in memory only (max 50) so copied
/// passwords never reach the disk; pins are saved through <see cref="IPinStore"/>.
/// </summary>
public sealed class ClipboardHistoryViewModel : ObservableObject, IWidget
{
    public const int MaxUnpinned = 50;

    /// <summary>Texts longer than this (~1 MB) aren't kept: rare, and costly to hold.</summary>
    public const int MaxTextChars = 512 * 1024;

    /// <summary>Unpinned history may use at most this much memory in total.</summary>
    public const long MaxTotalBytes = 24L * 1024 * 1024;

    private readonly IClipboardAccess clipboard;
    private readonly IPinStore pins;
    private readonly IClock clock;
    private readonly Func<byte[], ImageSource?> imageFor;

    public ClipboardHistoryViewModel(IClipboardAccess clipboard, IPinStore pins, IClock clock, Func<byte[], ImageSource?>? imageFor = null)
    {
        this.clipboard = clipboard;
        this.pins = pins;
        this.clock = clock;
        this.imageFor = imageFor ?? (_ => null);

        foreach (var pinned in pins.Load())
        {
            Items.Add(new ClipItemViewModel(pinned, clock.Now, Thumb(pinned)) { IsPinned = true });
        }

        CopyCommand = new RelayCommand<ClipItemViewModel>(Copy);
        PinCommand = new RelayCommand<ClipItemViewModel>(TogglePin);
        DeleteCommand = new RelayCommand<ClipItemViewModel>(Delete);
        ClearCommand = new RelayCommand(Clear);

        clipboard.Copied += (_, content) => OnCopied(content);
    }

    public string Id => "clipboard";
    public string Title => "Clipboard";
    public int Priority => WidgetPriority.Never;
    public bool IsActive => false;

    public ObservableCollection<ClipItemViewModel> Items { get; } = [];

    public IRelayCommand<ClipItemViewModel> CopyCommand { get; }
    public IRelayCommand<ClipItemViewModel> PinCommand { get; }
    public IRelayCommand<ClipItemViewModel> DeleteCommand { get; }
    public IRelayCommand ClearCommand { get; }

    private int PinnedCount => Items.Count(i => i.IsPinned);

    /// <summary>
    /// False while the Clipboard widget is switched off in settings: copies are
    /// then not recorded at all (turning it off should mean "stop watching").
    /// </summary>
    public bool IsCapturing { get; set; } = true;

    private void OnCopied(ClipContent content)
    {
        if (!IsCapturing)
        {
            return;
        }

        if (!content.IsImage && (string.IsNullOrWhiteSpace(content.Text) || content.Text.Length > MaxTextChars))
        {
            return;
        }

        var existing = Items.FirstOrDefault(i => i.Content.SameAs(content));
        if (existing is not null)
        {
            existing.CopiedAt = clock.Now;
            existing.RefreshAge(clock.Now);
            if (!existing.IsPinned)
            {
                Items.Move(Items.IndexOf(existing), PinnedCount); // to the top of the unpinned part
            }
            return;
        }

        Items.Insert(PinnedCount, new ClipItemViewModel(content, clock.Now, Thumb(content)));

        // Drop the oldest unpinned items beyond the count or memory budget
        // (pins never count). The newest item is always kept.
        while (Items.Count - PinnedCount > 1
               && (Items.Count - PinnedCount > MaxUnpinned || UnpinnedBytes() > MaxTotalBytes))
        {
            Items.RemoveAt(Items.Count - 1);
        }
    }

    /// <summary>
    /// Re-words every "x ago" label for the current time. App calls this on a
    /// timer while there are items; time passing alone doesn't update the screen.
    /// </summary>
    public void RefreshAges()
    {
        var now = clock.Now;
        foreach (var item in Items)
        {
            item.RefreshAge(now);
        }
    }

    private long UnpinnedBytes()
    {
        long total = 0;
        foreach (var item in Items)
        {
            if (!item.IsPinned)
            {
                total += SizeOf(item.Content);
            }
        }
        return total;
    }

    // .NET strings are UTF-16: 2 bytes per character.
    private static long SizeOf(ClipContent c) => c.ImagePng?.Length ?? (c.Text?.Length ?? 0) * 2L;

    private void Copy(ClipItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }
        if (item.IsImage)
        {
            clipboard.SetImage(item.Content.ImagePng!);
        }
        else
        {
            clipboard.SetText(item.Content.Text!);
        }
        // The clipboard then raises Copied, which moves this item to the top.
    }

    private void TogglePin(ClipItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        var wasPinned = item.IsPinned;
        var index = Items.IndexOf(item);
        item.IsPinned = !wasPinned;

        // Pinned: move to the end of the pinned block. Unpinned: top of the rest.
        // (PinnedCount already reflects the new state.)
        var target = wasPinned ? PinnedCount : PinnedCount - 1;
        Items.Move(index, Math.Clamp(target, 0, Items.Count - 1));
        SavePins();
    }

    private void Delete(ClipItemViewModel? item)
    {
        if (item is null || !Items.Remove(item))
        {
            return;
        }
        if (item.IsPinned)
        {
            SavePins();
        }
    }

    private void Clear()
    {
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (!Items[i].IsPinned)
            {
                Items.RemoveAt(i);
            }
        }
    }

    private void SavePins() =>
        pins.Save(Items.Where(i => i.IsPinned).Select(i => i.Content).ToList());

    private ImageSource? Thumb(ClipContent content) =>
        content.ImagePng is { } png ? imageFor(png) : null;
}
