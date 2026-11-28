using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Isla.Widgets.Volume;

/// <summary>One app row in the mixer. Moving its slider changes that app's volume.</summary>
public sealed class AppVolumeViewModel : ObservableObject
{
    private readonly IAudioMixer mixer;
    private bool syncing; // true while copying values FROM Windows (don't write them back)

    public AppVolumeViewModel(AppAudio app, IAudioMixer mixer, ImageSource? icon)
    {
        this.mixer = mixer;
        Id = app.Id;
        Icon = icon;
        Update(app);
    }

    public string Id { get; }
    public ImageSource? Icon { get; }

    private string name = "";
    public string Name { get => name; private set => SetProperty(ref name, value); }

    private double volume;
    /// <summary>0..100 for the slider.</summary>
    public double Volume
    {
        get => volume;
        set
        {
            if (SetProperty(ref volume, Math.Clamp(value, 0, 100)) && !syncing)
            {
                mixer.SetAppVolume(Id, (float)(volume / 100));
            }
        }
    }

    private bool muted;
    public bool Muted
    {
        get => muted;
        set
        {
            if (SetProperty(ref muted, value) && !syncing)
            {
                mixer.SetAppMuted(Id, value);
            }
        }
    }

    /// <summary>Copies Windows' current values in, without sending them back.</summary>
    public void Update(AppAudio app)
    {
        syncing = true;
        Name = app.Name;
        Volume = app.Volume * 100;
        Muted = app.Muted;
        syncing = false;
    }
}

/// <summary>
/// Master volume plus a row per app. Peeks the island when the volume changes
/// from outside Isla (keyboard volume keys, the tray), like a phone's volume HUD.
/// </summary>
public sealed class VolumeMixerViewModel : ObservableObject, IWidget, IPeekSource
{
    private readonly IAudioMixer mixer;
    private readonly Func<string, ImageSource?> iconFor;
    private bool syncing;

    // What Isla itself last sent. When Windows echoes exactly this back, the
    // change was ours (a slider), so no peek.
    private (float Volume, bool Muted)? lastPushed;

    public VolumeMixerViewModel(IAudioMixer mixer, Func<string, ImageSource?>? iconFor = null)
    {
        this.mixer = mixer;
        this.iconFor = iconFor ?? (_ => null);
        SyncMaster();
        mixer.MasterChanged += (_, _) => OnMasterChanged();
        mixer.AppsChanged += (_, _) => RefreshApps();
    }

    public string Id => "volume";
    public string Title => "Volume";
    public int Priority => WidgetPriority.Never;
    public bool IsActive => false;

    public event EventHandler? PeekRequested;

    public ObservableCollection<AppVolumeViewModel> Apps { get; } = [];

    private double masterVolume;
    /// <summary>0..100 for the slider.</summary>
    public double MasterVolume
    {
        get => masterVolume;
        set
        {
            if (SetProperty(ref masterVolume, Math.Clamp(value, 0, 100)))
            {
                OnPropertyChanged(nameof(MasterText));
                if (!syncing)
                {
                    Push(() => mixer.SetMasterVolume((float)(masterVolume / 100)));
                }
            }
        }
    }

    private bool masterMuted;
    public bool MasterMuted
    {
        get => masterMuted;
        set
        {
            if (SetProperty(ref masterMuted, value))
            {
                OnPropertyChanged(nameof(MasterText));
                if (!syncing)
                {
                    Push(() => mixer.SetMasterMuted(value));
                }
            }
        }
    }

    public string MasterText => MasterMuted ? "Muted" : $"{Math.Round(MasterVolume)}%";

    /// <summary>Re-reads the app list: keeps existing rows (by id), adds new, drops gone.</summary>
    public void RefreshApps()
    {
        var current = mixer.GetApps();
        for (var i = Apps.Count - 1; i >= 0; i--)
        {
            if (!current.Any(a => a.Id == Apps[i].Id))
            {
                Apps.RemoveAt(i);
            }
        }
        foreach (var app in current)
        {
            var row = Apps.FirstOrDefault(r => r.Id == app.Id);
            if (row is null)
            {
                Apps.Add(new AppVolumeViewModel(app, mixer, app.IconPath is { } path ? iconFor(path) : null));
            }
            else
            {
                row.Update(app);
            }
        }
    }

    private void Push(Action send)
    {
        lastPushed = ((float)(masterVolume / 100), masterMuted);
        send();
    }

    private void OnMasterChanged()
    {
        var now = (mixer.MasterVolume, mixer.MasterMuted);
        var fromIsla = lastPushed is { } p && Math.Abs(p.Volume - now.MasterVolume) < 0.005f && p.Muted == now.MasterMuted;
        lastPushed = null;

        var changed = Math.Abs(masterVolume - now.MasterVolume * 100) > 0.4 || masterMuted != now.MasterMuted;
        SyncMaster();
        if (!fromIsla && changed)
        {
            PeekRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SyncMaster()
    {
        syncing = true;
        MasterVolume = mixer.MasterVolume * 100;
        MasterMuted = mixer.MasterMuted;
        syncing = false;
    }
}
