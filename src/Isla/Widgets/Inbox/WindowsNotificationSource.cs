using System.Collections.Concurrent;
using Isla.Interop;
using Isla.Widgets.Launcher;
using Isla.Widgets.NowPlaying;
using Windows.ApplicationModel;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace Isla.Widgets.Inbox;

/// <summary>
/// Adapter over Windows' <see cref="UserNotificationListener"/> that turns toast
/// notifications into <see cref="NotificationItem"/> snapshots, marshaling
/// <see cref="Changed"/> and <see cref="Added"/> onto the captured UI
/// <see cref="SynchronizationContext"/>.
/// <para>
/// Unpackaged runs (no MSIX / sparse package identity) stop at
/// <see cref="PackageIdentity.HasIdentity"/> and stay in
/// <see cref="NotificationAccessStatus.NeedsIdentity"/> without touching WinRT.
/// </para>
/// </summary>
public sealed class WindowsNotificationSource : INotificationSource, IDisposable
{
    private const int MaxLogoBytes = 512 * 1024;
    private const int MaxLogoCacheEntries = 256;

    private readonly SynchronizationContext? uiContext;
    private readonly IProcessLauncher launcher;
    private readonly ErrorLog log;
    private readonly object subscriptionLock = new();
    private readonly object publishLock = new();
    private readonly HashSet<uint> knownIds = [];
    private readonly ConcurrentDictionary<string, byte[]?> logoCache = new(StringComparer.OrdinalIgnoreCase);

    private UserNotificationListener? listener;
    private int refreshVersion;
    private bool hasInitialSnapshot;
    private bool subscribed;
    private bool disposed;

    private WindowsNotificationSource(
        UserNotificationListener? listener,
        SynchronizationContext? uiContext,
        IProcessLauncher launcher,
        ErrorLog log,
        NotificationAccessStatus initialStatus)
    {
        this.listener = listener;
        this.uiContext = uiContext;
        this.launcher = launcher;
        this.log = log;
        AccessStatus = initialStatus;
    }

    public NotificationAccessStatus AccessStatus { get; private set; }

    public IReadOnlyList<NotificationItem> Current { get; private set; } = Array.Empty<NotificationItem>();

    public event EventHandler? Changed;

    public event EventHandler<NotificationItem>? Added;

    /// <summary>
    /// Creates a source immediately without querying WinRT or prompting for access.
    /// Captures <see cref="SynchronizationContext.Current"/> so a subsequent
    /// <see cref="RequestAccessAsync"/> call marshals updates back to the UI thread.
    /// </summary>
    public static WindowsNotificationSource CreateUnstarted(IProcessLauncher launcher, ErrorLog log)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(log);

        SynchronizationContext? ui = SynchronizationContext.Current;
        NotificationAccessStatus initialStatus = PackageIdentity.HasIdentity
            ? NotificationAccessStatus.Unavailable
            : NotificationAccessStatus.NeedsIdentity;
        return new WindowsNotificationSource(null, ui, launcher, log, initialStatus);
    }

    /// <summary>
    /// Call from the UI thread. Never throws: unpackaged runs return immediately
    /// with <see cref="NotificationAccessStatus.NeedsIdentity"/>.
    /// </summary>
    public static async Task<WindowsNotificationSource> CreateAsync(IProcessLauncher launcher, ErrorLog log)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(log);

        SynchronizationContext? ui = SynchronizationContext.Current;
        if (!PackageIdentity.HasIdentity)
        {
            return new WindowsNotificationSource(null, ui, launcher, log, NotificationAccessStatus.NeedsIdentity);
        }

        UserNotificationListener? listener = SafeGetListener(log);
        var source = new WindowsNotificationSource(listener, ui, launcher, log, NotificationAccessStatus.Unavailable);
        if (listener is not null)
        {
            await source.RequestAccessAsync();
        }
        return source;
    }

    public async Task RequestAccessAsync()
    {
        if (Volatile.Read(ref disposed))
        {
            return;
        }

        if (!PackageIdentity.HasIdentity)
        {
            AccessStatus = NotificationAccessStatus.NeedsIdentity;
            return;
        }

        UserNotificationListener? activeListener = EnsureListener();
        if (activeListener is null)
        {
            Publish(
                Interlocked.Increment(ref refreshVersion),
                NotificationAccessStatus.Unavailable,
                Array.Empty<NotificationItem>(),
                emitAdded: false);
            return;
        }

        int version = Interlocked.Increment(ref refreshVersion);
        NotificationAccessStatus nextStatus;
        try
        {
            UserNotificationListenerAccessStatus raw = await activeListener.RequestAccessAsync();
            nextStatus = MapAccessStatus(raw);
        }
        catch (Exception ex)
        {
            log.Append(ex);
            nextStatus = NotificationAccessStatus.Unavailable;
        }

        if (Volatile.Read(ref disposed) || version != Volatile.Read(ref refreshVersion))
        {
            return;
        }

        if (nextStatus != NotificationAccessStatus.Allowed)
        {
            Unsubscribe();
            Publish(version, nextStatus, Array.Empty<NotificationItem>(), emitAdded: false);
            return;
        }

        // Initial snapshot seeds knownIds quietly so existing Action Center backlog never peeks.
        var (snapshot, revokedStatus) = await ReadSnapshotAsync(activeListener, checkAccessRevoked: true);
        if (Volatile.Read(ref disposed) || version != Volatile.Read(ref refreshVersion))
        {
            return;
        }

        if (revokedStatus is { } status)
        {
            Unsubscribe();
            Publish(version, status, Array.Empty<NotificationItem>(), emitAdded: false);
            return;
        }

        Publish(version, NotificationAccessStatus.Allowed, snapshot, emitAdded: false);
        Subscribe(activeListener);
    }

    public void Dismiss(uint id)
    {
        UserNotificationListener? activeListener = Volatile.Read(ref listener);
        if (Volatile.Read(ref disposed) || activeListener is null)
        {
            return;
        }

        try
        {
            activeListener.RemoveNotification(id);
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }
    }

    public void OpenApp(string appUserModelId)
    {
        if (Volatile.Read(ref disposed))
        {
            return;
        }

        string? target = NotificationAppLauncher.BuildShellTarget(appUserModelId);
        if (target is null)
        {
            return;
        }

        try
        {
            string args = target.Contains(' ') ? $"\"{target}\"" : target;
            launcher.Start("explorer.exe", args);
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }
    }

    public void Dispose()
    {
        lock (subscriptionLock)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            UnsubscribeLocked();
        }
    }

    /// <summary>
    /// Resolves a non-blank app display name from Windows' display info, falling back
    /// to <see cref="AppNames.FromAppId"/> and finally <c>"Notification"</c>.
    /// </summary>
    public static string ResolveAppName(string? displayName, string? aumid)
    {
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            return displayName.Trim();
        }

        string fromAumid = AppNames.FromAppId(aumid ?? "").Trim();
        return fromAumid.Length > 0 ? fromAumid : "Notification";
    }

    /// <summary>
    /// Extracts the title (first non-blank line) and body (remaining non-blank lines
    /// joined with a single space) from raw toast text elements.
    /// </summary>
    public static (string Title, string Body) ExtractText(IEnumerable<string?> rawLines)
    {
        var lines = new List<string>();
        foreach (string? raw in rawLines)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            foreach (string segment in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = segment.Trim();
                if (trimmed.Length > 0)
                {
                    lines.Add(trimmed);
                }
            }
        }

        if (lines.Count == 0)
        {
            return ("", "");
        }

        string title = lines[0];
        string body = lines.Count > 1 ? string.Join(" ", lines.Skip(1)) : "";
        return (title, body);
    }

    /// <summary>
    /// Syncs <paramref name="knownIds"/> to match <paramref name="snapshot"/> (pruning
    /// removed IDs so reused IDs work cleanly) and returns items newly seen in this batch.
    /// </summary>
    public static IReadOnlyList<NotificationItem> DiffKnownIds(
        HashSet<uint> knownIds,
        IReadOnlyList<NotificationItem> snapshot,
        bool emitAdded)
    {
        List<NotificationItem>? added = emitAdded ? [] : null;
        var nextIds = new HashSet<uint>(snapshot.Count);

        foreach (NotificationItem item in snapshot)
        {
            bool addedToNext = nextIds.Add(item.Id);
            if (emitAdded && addedToNext && !knownIds.Contains(item.Id))
            {
                added!.Add(item);
            }
        }

        knownIds.Clear();
        knownIds.UnionWith(nextIds);
        return added ?? (IReadOnlyList<NotificationItem>)Array.Empty<NotificationItem>();
    }

    /// <summary>
    /// Applies one status/snapshot update to the tracked notification state, preserving
    /// existing <paramref name="current"/>, <paramref name="knownIds"/>, and
    /// <paramref name="hasInitialSnapshot"/> when <paramref name="snapshot"/> is <see langword="null"/>
    /// due to a transient read error while access remains <see cref="NotificationAccessStatus.Allowed"/>.
    /// </summary>
    public static IReadOnlyList<NotificationItem> ApplyStateTransition(
        HashSet<uint> knownIds,
        ref bool hasInitialSnapshot,
        ref NotificationAccessStatus accessStatus,
        ref IReadOnlyList<NotificationItem> current,
        NotificationAccessStatus nextStatus,
        IReadOnlyList<NotificationItem>? snapshot,
        bool emitAdded)
    {
        if (nextStatus != NotificationAccessStatus.Allowed)
        {
            knownIds.Clear();
            hasInitialSnapshot = false;
            accessStatus = nextStatus;
            current = Array.Empty<NotificationItem>();
            return Array.Empty<NotificationItem>();
        }

        accessStatus = NotificationAccessStatus.Allowed;
        if (snapshot is null)
        {
            return Array.Empty<NotificationItem>();
        }

        bool allowAdded = emitAdded && hasInitialSnapshot;
        IReadOnlyList<NotificationItem> added = DiffKnownIds(knownIds, snapshot, allowAdded);
        hasInitialSnapshot = true;
        current = snapshot;
        return added;
    }

    private static NotificationAccessStatus MapAccessStatus(UserNotificationListenerAccessStatus status) =>
        status switch
        {
            UserNotificationListenerAccessStatus.Allowed => NotificationAccessStatus.Allowed,
            UserNotificationListenerAccessStatus.Denied => NotificationAccessStatus.Denied,
            _ => NotificationAccessStatus.Unavailable,
        };

    private UserNotificationListener? EnsureListener()
    {
        UserNotificationListener? existing = Volatile.Read(ref listener);
        if (existing is not null)
        {
            return existing;
        }

        UserNotificationListener? created = SafeGetListener(log);
        if (created is null)
        {
            return null;
        }

        return Interlocked.CompareExchange(ref listener, created, null) ?? created;
    }

    private static UserNotificationListener? SafeGetListener(ErrorLog log)
    {
        try
        {
            return UserNotificationListener.Current;
        }
        catch (Exception ex)
        {
            log.Append(ex);
            return null;
        }
    }

    private static NotificationAccessStatus? SafeGetAccessStatus(UserNotificationListener activeListener)
    {
        try
        {
            return MapAccessStatus(activeListener.GetAccessStatus());
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Subscribe(UserNotificationListener activeListener)
    {
        lock (subscriptionLock)
        {
            if (disposed || subscribed)
            {
                return;
            }

            try
            {
                activeListener.NotificationChanged += OnNotificationChanged;
                subscribed = true;
            }
            catch (Exception ex)
            {
                log.Append(ex);
            }
        }
    }

    private void Unsubscribe()
    {
        lock (subscriptionLock)
        {
            UnsubscribeLocked();
        }
    }

    private void UnsubscribeLocked()
    {
        if (!subscribed || listener is null)
        {
            return;
        }

        try
        {
            listener.NotificationChanged -= OnNotificationChanged;
        }
        catch (Exception)
        {
            // Listener may already be unavailable during shutdown.
        }

        subscribed = false;
    }

    private void OnNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args) =>
        _ = RefreshAsync();

    private async Task RefreshAsync()
    {
        UserNotificationListener? activeListener = Volatile.Read(ref listener);
        if (Volatile.Read(ref disposed) || activeListener is null)
        {
            return;
        }

        int version = Interlocked.Increment(ref refreshVersion);
        var (snapshot, revokedStatus) = await ReadSnapshotAsync(activeListener, checkAccessRevoked: true);
        if (Volatile.Read(ref disposed) || version != Volatile.Read(ref refreshVersion))
        {
            return;
        }

        if (revokedStatus is { } status)
        {
            Unsubscribe();
            Publish(version, status, Array.Empty<NotificationItem>(), emitAdded: false);
            return;
        }

        if (snapshot is not null)
        {
            Publish(version, NotificationAccessStatus.Allowed, snapshot, emitAdded: true);
        }
    }

    private async Task<(IReadOnlyList<NotificationItem>? Items, NotificationAccessStatus? RevokedStatus)> ReadSnapshotAsync(
        UserNotificationListener activeListener,
        bool checkAccessRevoked)
    {
        IReadOnlyList<UserNotification> rawNotifications;
        try
        {
            rawNotifications = await activeListener.GetNotificationsAsync(NotificationKinds.Toast);
        }
        catch (Exception ex)
        {
            log.Append(ex);
            if (checkAccessRevoked)
            {
                NotificationAccessStatus? currentAccess = SafeGetAccessStatus(activeListener);
                if (currentAccess is not null && currentAccess != NotificationAccessStatus.Allowed)
                {
                    return (null, currentAccess);
                }
            }
            return (null, null);
        }

        var items = new List<NotificationItem>(rawNotifications.Count);
        foreach (UserNotification raw in rawNotifications)
        {
            if (Volatile.Read(ref disposed))
            {
                return (null, null);
            }

            NotificationItem? item = await TryBuildItemAsync(raw);
            if (item is not null)
            {
                items.Add(item);
            }
        }

        return (items, null);
    }

    private async Task<NotificationItem?> TryBuildItemAsync(UserNotification raw)
    {
        uint id;
        DateTimeOffset createdAt;
        try
        {
            id = raw.Id;
            createdAt = raw.CreationTime;
        }
        catch (Exception ex)
        {
            log.Append(ex);
            return null;
        }

        AppInfo? appInfo = null;
        string aumid = "";
        string displayName = "";
        try
        {
            appInfo = raw.AppInfo;
            aumid = appInfo?.AppUserModelId ?? "";
            displayName = appInfo?.DisplayInfo?.DisplayName ?? "";
        }
        catch (Exception)
        {
            // AppInfo can fail for legacy Win32 or uninstalled apps; fall back to AUMID.
        }

        string appName = ResolveAppName(displayName, aumid);

        IReadOnlyList<string?> textValues = Array.Empty<string?>();
        try
        {
            NotificationVisual? visual = raw.Notification?.Visual;
            NotificationBinding? binding = visual?.GetBinding(KnownNotificationBindings.ToastGeneric)
                ?? visual?.Bindings?.FirstOrDefault();
            IReadOnlyList<AdaptiveNotificationText>? elements = binding?.GetTextElements();
            if (elements is not null)
            {
                textValues = elements.Select(e => (string?)e.Text).ToArray();
            }
        }
        catch (Exception ex)
        {
            log.Append(ex);
        }

        (string title, string body) = ExtractText(textValues);
        byte[]? iconBytes = await GetOrReadLogoAsync(aumid, appInfo);

        return new NotificationItem(
            Id: id,
            AppName: appName,
            AppUserModelId: aumid,
            Title: title,
            Body: body,
            CreatedAt: createdAt,
            AppIconBytes: iconBytes);
    }

    private async Task<byte[]?> GetOrReadLogoAsync(string aumid, AppInfo? appInfo)
    {
        if (!string.IsNullOrEmpty(aumid) && logoCache.TryGetValue(aumid, out byte[]? cached))
        {
            return cached;
        }

        (bool ok, byte[]? bytes) = await TryReadLogoAsync(appInfo);
        if (ok && !string.IsNullOrEmpty(aumid) && logoCache.Count < MaxLogoCacheEntries)
        {
            logoCache[aumid] = bytes;
        }
        return bytes;
    }

    private static async Task<(bool Ok, byte[]? Bytes)> TryReadLogoAsync(AppInfo? appInfo)
    {
        if (appInfo is null)
        {
            return (false, null);
        }

        try
        {
            var reference = appInfo.DisplayInfo?.GetLogo(new Windows.Foundation.Size(64, 64));
            if (reference is null)
            {
                return (true, null);
            }

            using var winStream = await reference.OpenReadAsync();
            if (winStream is null || winStream.Size is 0 or > MaxLogoBytes)
            {
                return (true, null);
            }

            using var stream = winStream.AsStreamForRead();
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            return (true, copy.Length <= MaxLogoBytes ? copy.ToArray() : null);
        }
        catch (Exception)
        {
            return (false, null); // app icon is optional
        }
    }

    private void Publish(
        int version,
        NotificationAccessStatus status,
        IReadOnlyList<NotificationItem>? snapshot,
        bool emitAdded)
    {
        PostToUi(() =>
        {
            IReadOnlyList<NotificationItem> addedItems;
            lock (publishLock)
            {
                if (Volatile.Read(ref disposed) || version != Volatile.Read(ref refreshVersion))
                {
                    return;
                }

                NotificationAccessStatus accessStatus = AccessStatus;
                IReadOnlyList<NotificationItem> current = Current;
                addedItems = ApplyStateTransition(
                    knownIds,
                    ref hasInitialSnapshot,
                    ref accessStatus,
                    ref current,
                    status,
                    snapshot,
                    emitAdded);
                AccessStatus = accessStatus;
                Current = current;
            }

            Changed?.Invoke(this, EventArgs.Empty);
            foreach (NotificationItem item in addedItems)
            {
                if (Volatile.Read(ref disposed))
                {
                    break;
                }

                Added?.Invoke(this, item);
            }
        });
    }

    private void PostToUi(Action action)
    {
        if (uiContext is null || ReferenceEquals(SynchronizationContext.Current, uiContext))
        {
            action();
        }
        else
        {
            uiContext.Post(_ => action(), null);
        }
    }
}
