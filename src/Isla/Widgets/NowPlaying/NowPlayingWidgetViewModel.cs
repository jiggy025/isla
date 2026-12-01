using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Isla.Audio;
using Isla.Widgets.ClockBattery;

namespace Isla.Widgets.NowPlaying;

/// <summary>
/// The Now Playing widget. Turns <see cref="MediaSnapshot"/>s into display text,
/// keeps the seek position moving between updates, and asks the island to peek
/// when a new track starts. It owns the collapsed pill only while playing.
/// </summary>
public sealed class NowPlayingWidgetViewModel : ObservableObject, IWidget, IPeekSource
{
    private readonly IMediaSource source;
    private readonly IClock clock;
    private readonly Func<byte[], ImageSource?> imageFor;
    private readonly IAudioSpectrumSource spectrumSource;
    private readonly Func<ImageSource?, Color, Brush?> accentBrushFor;
    private readonly Func<string, MediaAppInfo?> appInfoFor;
    // Memoization: the lookup talks to the Windows shell, so ask once per app id.
    private readonly Dictionary<string, MediaAppInfo?> appInfoCache = new(StringComparer.Ordinal);

    private MediaSnapshot snapshot;
    private byte[]? lastThumbnail;
    private Color pillBackground = Color.FromRgb(0x0E, 0x0E, 0x0E);
    private bool hostWantsVisualizer;

    public NowPlayingWidgetViewModel(
        IMediaSource source,
        IClock clock,
        Func<byte[], ImageSource?>? imageFor = null,
        IAudioSpectrumSource? spectrumSource = null,
        Func<ImageSource?, Color, Brush?>? accentBrushFor = null,
        Func<string, MediaAppInfo?>? appInfoFor = null)
    {
        this.appInfoFor = appInfoFor ?? (_ => null);
        this.source = source;
        this.clock = clock;
        this.imageFor = imageFor ?? (_ => null);
        this.spectrumSource = spectrumSource ?? NullAudioSpectrumSource.Instance;
        this.accentBrushFor = accentBrushFor ?? DefaultAccentBrushFor;
        snapshot = source.Current; // before the commands: their CanExecute reads it

        // AsyncRelayCommand: like RelayCommand, but for methods that return a Task.
        // The second argument decides whether the button is enabled.
        PlayPauseCommand = new AsyncRelayCommand(() => source.PlayPauseAsync(), () => snapshot.CanPlayPause);
        NextCommand = new AsyncRelayCommand(() => source.NextAsync(), () => snapshot.CanNext);
        PreviousCommand = new AsyncRelayCommand(() => source.PreviousAsync(), () => snapshot.CanPrevious);
        SelectPlayerCommand = new RelayCommand<MediaPlayerChoice>(p =>
        {
            if (p is not null)
            {
                source.Select(p.AppId);
            }
        });
        SeekCommand = new AsyncRelayCommand<double>(
            fraction => source.SeekAsync(TimeSpan.FromTicks((long)(snapshot.Duration.Ticks * Math.Clamp(fraction, 0, 1)))),
            _ => snapshot.CanSeek && snapshot.Duration > TimeSpan.Zero);

        Apply(snapshot);
        source.Changed += (_, _) => OnSourceChanged();
    }

    public string Id => "media";
    public string Title => "Now Playing";
    public int Priority => WidgetPriority.Media;

    public event EventHandler? PeekRequested;

    public IAsyncRelayCommand PlayPauseCommand { get; }
    public IAsyncRelayCommand NextCommand { get; }
    public IAsyncRelayCommand PreviousCommand { get; }
    public IAsyncRelayCommand<double> SeekCommand { get; }
    public IRelayCommand<MediaPlayerChoice> SelectPlayerCommand { get; }

    /// <summary>Every app with media, for the switcher row.</summary>
    public ObservableCollection<MediaPlayerChoice> Players { get; } = [];

    private bool hasMultiplePlayers;
    /// <summary>The switcher only shows when there's a choice to make.</summary>
    public bool HasMultiplePlayers { get => hasMultiplePlayers; private set => SetProperty(ref hasMultiplePlayers, value); }

    private bool isActive;
    /// <summary>True only while something is actually playing.</summary>
    public bool IsActive { get => isActive; private set => SetProperty(ref isActive, value); }

    private bool hasSession;
    public bool HasSession { get => hasSession; private set => SetProperty(ref hasSession, value); }

    private string titleText = "";
    public string TitleText { get => titleText; private set => SetProperty(ref titleText, value); }

    private string artistText = "";
    public string ArtistText { get => artistText; private set => SetProperty(ref artistText, value); }

    private string appName = "";
    public string AppName { get => appName; private set => SetProperty(ref appName, value); }

    private string sourceLineText = "";
    /// <summary>"Artist  ·  App", or just "App" when there is no artist.</summary>
    public string SourceLineText { get => sourceLineText; private set => SetProperty(ref sourceLineText, value); }

    private bool isPlaying;
    public bool IsPlaying { get => isPlaying; private set => SetProperty(ref isPlaying, value); }

    private ImageSource? art;
    public ImageSource? Art
    {
        get => art;
        private set
        {
            if (SetProperty(ref art, value))
            {
                OnPropertyChanged(nameof(ShowAppIcon));
                OnPropertyChanged(nameof(ShowPlaceholder));
            }
        }
    }

    private ImageSource? appIcon;
    /// <summary>The playing app's own icon (e.g. Edge), shown when the media has no artwork.</summary>
    public ImageSource? AppIcon
    {
        get => appIcon;
        private set
        {
            if (SetProperty(ref appIcon, value))
            {
                OnPropertyChanged(nameof(ShowAppIcon));
                OnPropertyChanged(nameof(ShowPlaceholder));
            }
        }
    }

    /// <summary>No album art, but we know the app's icon.</summary>
    public bool ShowAppIcon => Art is null && AppIcon is not null;

    /// <summary>Neither album art nor an app icon: show the music note.</summary>
    public bool ShowPlaceholder => Art is null && AppIcon is null;

    private Brush? accentBrush;
    /// <summary>Album-art accent brush for the collapsed beat bars, or null to fall back to theme foreground.</summary>
    public Brush? AccentBrush { get => accentBrush; private set => SetProperty(ref accentBrush, value); }

    private bool isVisualizerActive;
    /// <summary>True only while the collapsed Now Playing pill is visible and audio is playing.</summary>
    public bool IsVisualizerActive { get => isVisualizerActive; private set => SetProperty(ref isVisualizerActive, value); }

    private bool showTimeline;
    /// <summary>False for live streams (no duration) and when nothing plays.</summary>
    public bool ShowTimeline { get => showTimeline; private set => SetProperty(ref showTimeline, value); }

    private bool canSeek;
    /// <summary>Whether the app allows seeking (for the seek bar's IsEnabled).</summary>
    public bool CanSeek { get => canSeek; private set => SetProperty(ref canSeek, value); }

    private string positionText = "0:00";
    public string PositionText { get => positionText; private set => SetProperty(ref positionText, value); }

    private string durationText = "0:00";
    public string DurationText { get => durationText; private set => SetProperty(ref durationText, value); }

    private double progress;
    /// <summary>0..1 along the track, for the seek bar.</summary>
    public double Progress { get => progress; private set => SetProperty(ref progress, value); }

    private string collapsedText = "";
    public string CollapsedText { get => collapsedText; private set => SetProperty(ref collapsedText, value); }

    /// <summary>Moves the position forward; called every second while the expanded view is visible.</summary>
    public void Tick() => UpdatePosition();

    /// <summary>Tells the widget whether its collapsed pill is currently visible and eligible to animate.</summary>
    public void SetVisualizerActive(bool active)
    {
        hostWantsVisualizer = active;
        SyncVisualizer();
    }

    /// <summary>Updates the pill background colour used to guarantee beat-bar contrast.</summary>
    public void SetPillBackground(Color background)
    {
        if (pillBackground == background)
        {
            return;
        }

        pillBackground = background;
        AccentBrush = Art is not null ? accentBrushFor(Art, pillBackground) : null;
    }

    /// <summary>Reads the latest 4 normalized audio frequency-band levels into <paramref name="destination"/>.</summary>
    public void ReadSpectrumBands(Span<float> destination) => spectrumSource.ReadBands(destination);

    private void OnSourceChanged()
    {
        var previous = snapshot;
        snapshot = source.Current;
        Apply(snapshot);

        // Peek only for a genuinely new track that is playing. Pause/resume,
        // seeking or a repeat of the same snapshot keep the same title+artist.
        // Compare cleaned titles: "(1) Facebook" → "(2) Facebook" is a new notification, not a new video.
        var newTrack = MediaTitles.Clean(snapshot.Title) != MediaTitles.Clean(previous.Title)
            || snapshot.Artist != previous.Artist;
        if (snapshot.HasSession && snapshot.IsPlaying && newTrack)
        {
            PeekRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Apply(MediaSnapshot s)
    {
        HasSession = s.HasSession;
        IsPlaying = s.HasSession && s.IsPlaying;
        // Browsers report an empty title between videos / during ads (or only an unread
        // counter, for sites that send no details): show the app instead.
        // Look the app up first, so a fallback title uses its proper name ("Microsoft Edge").
        var appInfo = s.HasSession ? AppInfoFor(s.AppId) : null;
        AppName = appInfo?.DisplayName ?? s.AppName;
        AppIcon = appInfo?.Icon;
        var cleanTitle = MediaTitles.Clean(s.Title);
        var title = cleanTitle.Length > 0 ? cleanTitle : AppName;
        TitleText = s.HasSession ? title : "Nothing playing";
        ArtistText = s.HasSession ? s.Artist : "";
        // The "·" only separates two things: with no artist, just the app.
        SourceLineText = ArtistText.Length > 0 ? $"{ArtistText}  ·  {AppName}" : AppName;
        CollapsedText = s.Artist.Length > 0 ? $"{title} — {s.Artist}" : title;
        ShowTimeline = s.HasSession && s.Duration > TimeSpan.Zero;
        CanSeek = ShowTimeline && s.CanSeek;
        DurationText = TimeFormat.Format(s.Duration);

        // Only decode the image and extract accent colour when the bytes actually changed.
        if (!ReferenceEquals(s.Thumbnail, lastThumbnail))
        {
            lastThumbnail = s.Thumbnail;
            Art = s.HasSession && s.Thumbnail is { Length: > 0 } bytes ? imageFor(bytes) : null;
            AccentBrush = Art is not null ? accentBrushFor(Art, pillBackground) : null;
        }
        if (!s.HasSession)
        {
            Art = null;
            AccentBrush = null;
        }

        SyncPlayers(s.AppId);
        UpdatePosition();
        SyncVisualizer();
        IsActive = IsPlaying; // last: the island re-picks the pill when this changes

        PlayPauseCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        PreviousCommand.NotifyCanExecuteChanged();
        SeekCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Keeps <see cref="Players"/> in step with the source. The list is rebuilt only when apps
    /// come or go; otherwise the same items are updated in place, so the row doesn't flicker.
    /// </summary>
    private void SyncPlayers(string shownAppId)
    {
        var infos = source.Players;
        var sameApps = infos.Count == Players.Count;
        for (var i = 0; sameApps && i < infos.Count; i++)
        {
            sameApps = infos[i].AppId == Players[i].AppId;
        }

        if (!sameApps)
        {
            Players.Clear();
            foreach (var info in infos)
            {
                var appInfo = AppInfoFor(info.AppId);
                Players.Add(new MediaPlayerChoice(info.AppId, appInfo?.DisplayName ?? info.AppName, appInfo?.Icon));
            }
        }

        for (var i = 0; i < infos.Count; i++)
        {
            Players[i].IsPlaying = infos[i].IsPlaying;
            Players[i].IsSelected = infos[i].AppId == shownAppId;
        }

        HasMultiplePlayers = Players.Count > 1;
    }

    private MediaAppInfo? AppInfoFor(string appId)
    {
        if (appId.Length == 0)
        {
            return null;
        }

        if (!appInfoCache.TryGetValue(appId, out var info))
        {
            try
            {
                info = appInfoFor(appId);
            }
            catch (Exception)
            {
                // Second line of defence: a failed lookup must not stop the rest of Apply
                // (title, buttons, IsActive) from updating. Treat it as "unknown app".
                info = null;
            }
            appInfoCache[appId] = info; // a null result is cached too: don't keep asking
        }

        return info;
    }

    private void SyncVisualizer()
    {
        var effective = hostWantsVisualizer && IsPlaying;
        if (effective != IsVisualizerActive || spectrumSource.IsActive != effective)
        {
            spectrumSource.SetActive(effective);
            IsVisualizerActive = effective;
        }
    }

    private static Brush? DefaultAccentBrushFor(ImageSource? image, Color background)
    {
        if (image is not BitmapSource bitmap)
        {
            return null;
        }

        var color = AlbumAccentColor.TryExtract(bitmap, background);
        if (color is null)
        {
            return null;
        }

        var brush = new SolidColorBrush(color.Value);
        brush.Freeze();
        return brush;
    }

    private void UpdatePosition()
    {
        var s = snapshot;
        var position = s.Position;
        if (s.HasSession && s.IsPlaying)
        {
            position += clock.Now - s.PositionUpdatedAt; // the app last told us this long ago
        }
        if (position < TimeSpan.Zero)
        {
            position = TimeSpan.Zero;
        }
        if (s.Duration > TimeSpan.Zero && position > s.Duration)
        {
            position = s.Duration;
        }

        PositionText = TimeFormat.Format(position);
        Progress = s.Duration > TimeSpan.Zero ? position.TotalSeconds / s.Duration.TotalSeconds : 0;
    }
}
