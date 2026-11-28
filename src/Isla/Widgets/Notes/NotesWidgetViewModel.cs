using CommunityToolkit.Mvvm.ComponentModel;

namespace Isla.Widgets.Notes;

/// <summary>
/// One autosaving scratchpad. Typing only marks the note "dirty"; App saves it
/// a moment later (and on exit). Saving on every keystroke would hit the disk
/// constantly — this batching is called "debouncing".
/// </summary>
public sealed class NotesWidgetViewModel : ObservableObject, IWidget
{
    private readonly INotesStore store;
    private readonly ErrorLog? log;

    public NotesWidgetViewModel(INotesStore store, ErrorLog? log = null)
    {
        this.store = store;
        this.log = log;
        text = store.Load();
    }

    public string Id => "notes";
    public string Title => "Notes";
    public int Priority => WidgetPriority.Never;
    public bool IsActive => false;

    private string text;
    public string Text
    {
        get => text;
        set
        {
            if (SetProperty(ref text, value ?? ""))
            {
                IsDirty = true;
            }
        }
    }

    private bool isDirty;
    /// <summary>True when there are unsaved changes.</summary>
    public bool IsDirty { get => isDirty; private set => SetProperty(ref isDirty, value); }

    public void SaveIfDirty()
    {
        if (!IsDirty)
        {
            return;
        }

        try
        {
            store.Save(Text);
            IsDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep the text and stay dirty: the next tick tries again.
            log?.Append(ex);
        }
    }
}
