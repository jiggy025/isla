using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Isla.Widgets;
using Isla.Widgets.Inbox;
using AppSettingsWidgetIds = Isla.Settings.WidgetIds;

namespace Isla.Tests;

public class InboxWidgetViewModelTests
{
    private sealed class FakeNotificationSource : INotificationSource
    {
        public NotificationAccessStatus AccessStatus { get; set; } = NotificationAccessStatus.Allowed;
        public List<NotificationItem> Items { get; } = [];
        public IReadOnlyList<NotificationItem> Current => Items;

        public List<uint> DismissedIds { get; } = [];
        public List<string> OpenedAumids { get; } = [];
        public int RequestAccessCalls { get; private set; }
        public NotificationAccessStatus StatusAfterRequestAccess { get; set; } = NotificationAccessStatus.Allowed;

        public event EventHandler? Changed;
        public event EventHandler<NotificationItem>? Added;

        public Task RequestAccessAsync()
        {
            RequestAccessCalls++;
            AccessStatus = StatusAfterRequestAccess;
            return Task.CompletedTask;
        }

        public void Dismiss(uint id) => DismissedIds.Add(id);

        public void OpenApp(string appUserModelId) => OpenedAumids.Add(appUserModelId);

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

        public void RaiseAdded(NotificationItem item, bool updateCurrentAndRaiseChanged = true)
        {
            if (updateCurrentAndRaiseChanged)
            {
                Items.Add(item);
                Changed?.Invoke(this, EventArgs.Empty);
            }

            Added?.Invoke(this, item);
        }
    }

    private sealed class FakeDnd(bool active = false) : IDoNotDisturbProvider
    {
        public bool Active { get; set; } = active;
        public bool IsDoNotDisturbActive() => Active;
    }

    private static readonly DateTimeOffset BaseTime =
        new(2026, 11, 28, 10, 0, 0, TimeSpan.FromHours(8));

    private static readonly ImageSource DummyIcon = CreateDummyIcon();

    private static ImageSource CreateDummyIcon()
    {
        var bmp = BitmapSource.Create(
            1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 255, 255, 255, 255 }, 4);
        bmp.Freeze();
        return bmp;
    }

    private static NotificationItem MakeItem(
        uint id,
        string appName,
        string aumid,
        int minutesOffset,
        string title = "Title",
        string body = "Body",
        byte[]? iconBytes = null) =>
        new(id, appName, aumid, title, body, BaseTime.AddMinutes(minutesOffset), iconBytes);

    private readonly FakeNotificationSource source = new();
    private readonly FakeDnd dnd = new();
    private int privacySettingsClicks;
    private int peeks;

    private sealed class FakeClock(DateTimeOffset now) : Isla.Widgets.ClockBattery.IClock
    {
        public DateTimeOffset Now { get; set; } = now;
    }

    private InboxWidgetViewModel Make(Func<byte[], ImageSource?>? decodeIcon = null, FakeClock? clock = null)
    {
        var vm = new InboxWidgetViewModel(
            source,
            dnd,
            decodeIcon ?? (_ => DummyIcon),
            () => privacySettingsClicks++,
            clock: clock);
        vm.PeekRequested += (_, _) => peeks++;
        return vm;
    }

    [Fact]
    public void Rows_show_their_real_age_from_the_start()
    {
        // Windows hands over toasts that may already be old when Isla starts.
        source.Items.Add(MakeItem(1, "Mail", "mail", 0));
        var vm = Make(clock: new FakeClock(BaseTime.AddMinutes(12)));

        Assert.Equal("12m ago", vm.Groups[0].Items[0].AgeText);
    }

    [Fact]
    public void Age_labels_move_on_when_refreshed()
    {
        var clock = new FakeClock(BaseTime);
        source.Items.Add(MakeItem(1, "Mail", "mail", 0));
        var vm = Make(clock: clock);
        var row = vm.Groups[0].Items[0];
        Assert.Equal("just now", row.AgeText);
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        clock.Now = BaseTime.AddHours(3);
        vm.RefreshAges();

        Assert.Equal("3h ago", row.AgeText);
        Assert.Contains(nameof(NotificationRowViewModel.AgeText), changed); // the screen hears about it
    }

    [Fact]
    public void Newly_added_toasts_get_an_age_too()
    {
        var clock = new FakeClock(BaseTime.AddMinutes(2));
        var vm = Make(clock: clock);

        source.RaiseAdded(MakeItem(7, "Chat", "chat", 0), updateCurrentAndRaiseChanged: false);

        Assert.Equal("2m ago", vm.Groups[0].Items[0].AgeText);
    }

    [Fact]
    public void Groups_notifications_by_app_newest_first()
    {
        var iconBytes = new byte[] { 1, 2, 3 };
        source.Items.Add(MakeItem(1, "Discord", "com.squirrel.Discord.Discord", 1, "Ping 1", "Hey", iconBytes));
        source.Items.Add(MakeItem(2, "Mail", "microsoft.windowscommunicationsapps_8wekyb3d8bbwe!App", 3, "Invoice", ""));
        source.Items.Add(MakeItem(3, "Discord", "COM.SQUIRREL.DISCORD.DISCORD", 5, "Ping 2", "Look here", iconBytes));

        var vm = Make();

        Assert.Equal(AppSettingsWidgetIds.Inbox, vm.Id);
        Assert.Equal("Inbox", vm.Title);
        Assert.Equal(WidgetPriority.Never, vm.Priority);
        Assert.False(vm.IsActive);

        Assert.Equal(3, vm.TotalCount);
        Assert.True(vm.HasNotifications);
        Assert.False(vm.ShowEmptyState);

        Assert.Equal(2, vm.Groups.Count);
        var discord = vm.Groups[0];
        var mail = vm.Groups[1];

        Assert.Equal("Discord", discord.AppName);
        Assert.Equal(2, discord.Count);
        Assert.Equal(BaseTime.AddMinutes(5), discord.LatestAt);
        Assert.True(discord.HasIcon);
        Assert.Same(DummyIcon, discord.Icon);
        Assert.Equal([3u, 1u], discord.Items.Select(i => i.Id));
        Assert.True(discord.Items[0].HasBody);
        Assert.True(discord.Items[0].HasIcon);

        Assert.Equal("Mail", mail.AppName);
        Assert.Equal(1, mail.Count);
        Assert.Equal(BaseTime.AddMinutes(3), mail.LatestAt);
        Assert.False(mail.HasIcon);
        Assert.Null(mail.Icon);
        var mailItem = Assert.Single(mail.Items);
        Assert.Equal(2u, mailItem.Id);
        Assert.False(mailItem.HasBody);
    }

    [Fact]
    public void Groups_fallback_to_app_name_case_insensitive_when_aumid_empty()
    {
        source.Items.Add(MakeItem(10, "Slack", "", 1, "Msg 1", "A"));
        source.Items.Add(MakeItem(11, "slack", "   ", 4, "Msg 2", "B"));

        var vm = Make();

        var slack = Assert.Single(vm.Groups);
        Assert.Equal(2, slack.Count);
        Assert.Equal([11u, 10u], slack.Items.Select(i => i.Id));
    }

    [Fact]
    public void Open_command_launches_notification_app()
    {
        var item = MakeItem(7, "Discord", "com.squirrel.Discord.Discord", 2);
        source.Items.Add(item);
        var vm = Make();

        var row = Assert.Single(Assert.Single(vm.Groups).Items);
        vm.OpenCommand.Execute(row);

        Assert.Equal(["com.squirrel.Discord.Discord"], source.OpenedAumids);
    }

    [Fact]
    public void Dismiss_removes_item_and_prunes_empty_group()
    {
        source.Items.Add(MakeItem(1, "Discord", "Discord!App", 1));
        source.Items.Add(MakeItem(2, "Mail", "Mail!App", 3));
        source.Items.Add(MakeItem(3, "Discord", "Discord!App", 5));
        var vm = Make();

        // Dismiss newest Discord item -> Discord LatestAt drops below Mail, re-ordering groups.
        var newestDiscord = vm.Groups[0].Items[0];
        vm.DismissCommand.Execute(newestDiscord);

        Assert.Equal([3u], source.DismissedIds);
        Assert.Equal(2, vm.TotalCount);
        Assert.Equal(["Mail", "Discord"], vm.Groups.Select(g => g.AppName));
        Assert.Equal(1, vm.Groups[1].Count);
        Assert.Equal(BaseTime.AddMinutes(1), vm.Groups[1].LatestAt);

        // Dismiss the sole Mail item -> Mail group pruned.
        var mailRow = vm.Groups[0].Items[0];
        vm.DismissCommand.Execute(mailRow);

        Assert.Equal([3u, 2u], source.DismissedIds);
        var remainingGroup = Assert.Single(vm.Groups);
        Assert.Equal("Discord", remainingGroup.AppName);
        Assert.Equal(1, vm.TotalCount);
        Assert.True(vm.HasNotifications);

        // Dismiss the last remaining item -> ShowEmptyState flips true.
        vm.DismissCommand.Execute(remainingGroup.Items[0]);

        Assert.Equal([3u, 2u, 1u], source.DismissedIds);
        Assert.Empty(vm.Groups);
        Assert.Equal(0, vm.TotalCount);
        Assert.False(vm.HasNotifications);
        Assert.True(vm.ShowEmptyState);
    }

    [Fact]
    public void Dismiss_group_and_clear_all_remove_matching_ids()
    {
        source.Items.Add(MakeItem(1, "Discord", "Discord!App", 1));
        source.Items.Add(MakeItem(2, "Discord", "Discord!App", 5));
        source.Items.Add(MakeItem(3, "Mail", "Mail!App", 3));
        source.Items.Add(MakeItem(4, "Calendar", "Calendar!App", 2));
        var vm = Make();

        var discordGroup = vm.Groups[0];
        vm.DismissGroupCommand.Execute(discordGroup);

        Assert.Equal([2u, 1u], source.DismissedIds);
        Assert.Equal(["Mail", "Calendar"], vm.Groups.Select(g => g.AppName));
        Assert.Equal(2, vm.TotalCount);

        vm.ClearAllCommand.Execute(null);

        Assert.Equal([2u, 1u, 3u, 4u], source.DismissedIds);
        Assert.Empty(vm.Groups);
        Assert.Equal(0, vm.TotalCount);
        Assert.False(vm.HasNotifications);
        Assert.True(vm.ShowEmptyState);
    }

    [Fact]
    public void Incoming_notification_peeks_when_dnd_off()
    {
        dnd.Active = false;
        var vm = Make();

        var incoming = MakeItem(42, "Slack", "Slack!App", 10, "DM", "Are you free?");
        source.RaiseAdded(incoming);

        Assert.Equal(1, peeks);
        Assert.NotNull(vm.LatestPeek);
        Assert.Equal(42u, vm.LatestPeek!.Id);
        Assert.False(vm.IsDoNotDisturb);
    }

    [Fact]
    public void Incoming_notification_does_not_peek_during_do_not_disturb()
    {
        dnd.Active = true;
        var vm = Make();

        // Also verifies Added without preceding Changed still adds item to Groups.
        var incoming = MakeItem(99, "Slack", "Slack!App", 10, "DM", "Ping");
        source.RaiseAdded(incoming, updateCurrentAndRaiseChanged: false);

        Assert.Equal(0, peeks);
        Assert.True(vm.IsDoNotDisturb);
        Assert.Null(vm.LatestPeek);
        var group = Assert.Single(vm.Groups);
        Assert.Equal(99u, Assert.Single(group.Items).Id);
    }

    [Fact]
    public void Disabled_widget_suppresses_peeks()
    {
        dnd.Active = false;
        var vm = Make();
        vm.IsPeekingEnabled = false;

        var incoming = MakeItem(55, "Mail", "Mail!App", 12, "Subject", "Body");
        source.RaiseAdded(incoming);

        Assert.Equal(0, peeks);
        Assert.Null(vm.LatestPeek);
        Assert.Single(vm.Groups);
    }

    [Fact]
    public async Task Access_status_flags_reflect_source()
    {
        source.AccessStatus = NotificationAccessStatus.NeedsIdentity;
        var vm = Make();

        Assert.Equal(NotificationAccessStatus.NeedsIdentity, vm.AccessStatus);
        Assert.True(vm.NeedsIdentity);
        Assert.False(vm.IsAccessDenied);
        Assert.False(vm.IsAllowed);
        Assert.False(vm.ShowEmptyState);

        source.AccessStatus = NotificationAccessStatus.Denied;
        source.RaiseChanged();

        Assert.Equal(NotificationAccessStatus.Denied, vm.AccessStatus);
        Assert.False(vm.NeedsIdentity);
        Assert.True(vm.IsAccessDenied);
        Assert.False(vm.IsAllowed);
        Assert.False(vm.ShowEmptyState);

        vm.OpenPrivacySettingsCommand.Execute(null);
        Assert.Equal(1, privacySettingsClicks);

        source.AccessStatus = NotificationAccessStatus.Unavailable;
        source.RaiseChanged();

        Assert.Equal(NotificationAccessStatus.Unavailable, vm.AccessStatus);
        Assert.False(vm.NeedsIdentity);
        Assert.False(vm.IsAccessDenied);
        Assert.False(vm.IsAllowed);
        Assert.False(vm.ShowEmptyState);

        source.StatusAfterRequestAccess = NotificationAccessStatus.Allowed;
        await vm.RequestAccessCommand.ExecuteAsync(null);

        Assert.Equal(1, source.RequestAccessCalls);
        Assert.Equal(NotificationAccessStatus.Allowed, vm.AccessStatus);
        Assert.False(vm.NeedsIdentity);
        Assert.False(vm.IsAccessDenied);
        Assert.True(vm.IsAllowed);
        Assert.True(vm.ShowEmptyState);
    }

    [Fact]
    public void HideWidgetCommand_invokes_callback_when_provided()
    {
        var hidden = 0;
        var vm = new InboxWidgetViewModel(source, dnd, _ => DummyIcon, () => { }, () => hidden++);

        Assert.True(vm.CanHideWidget);
        vm.HideWidgetCommand.Execute(null);
        Assert.Equal(1, hidden);
    }

    [Fact]
    public void WidgetTemplates_registers_inbox_peek_and_expanded_templates()
    {
        var templatesPath = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(CallerPath())!, "..", "..", "src", "Isla", "Island", "WidgetTemplates.xaml"));
        var doc = XDocument.Load(templatesPath);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var keys = doc.Descendants()
            .Select(e => e.Attribute(x + "Key")?.Value)
            .Where(k => k is not null)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains($"{nameof(InboxWidgetViewModel)}.Peek", keys);
        Assert.Contains($"{nameof(InboxWidgetViewModel)}.Expanded", keys);
    }

    [Fact]
    public void Inbox_views_reference_only_defined_resources_and_theme_brushes()
    {
        var sharedPath = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(CallerPath())!, "..", "..", "src", "Isla", "Island", "SharedStyles.xaml"));
        var sharedDoc = XDocument.Load(sharedPath);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var sharedKeys = sharedDoc.Descendants()
            .Select(e => e.Attribute(x + "Key")?.Value)
            .Where(k => k is not null)
            .ToHashSet(StringComparer.Ordinal);

        var inboxDir = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(CallerPath())!, "..", "..", "src", "Isla", "Widgets", "Inbox"));

        foreach (var viewName in new[] { "InboxPeekView.xaml", "InboxExpandedView.xaml" })
        {
            var viewDoc = XDocument.Load(Path.Combine(inboxDir, viewName));
            var localKeys = viewDoc.Descendants()
                .Select(e => e.Attribute(x + "Key")?.Value)
                .Where(k => k is not null)
                .ToHashSet(StringComparer.Ordinal);

            var allAttrValues = viewDoc.Descendants().Attributes().Select(a => a.Value).ToList();
            foreach (var val in allAttrValues)
            {
                if (val.Contains("StaticResource ", StringComparison.Ordinal))
                {
                    var key = val.Split("StaticResource ")[1].TrimEnd('}', ' ').Split(',')[0].Trim();
                    Assert.True(sharedKeys.Contains(key) || localKeys.Contains(key),
                        $"{viewName} references missing StaticResource '{key}'");
                }

                Assert.DoesNotContain("White", val, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private static string CallerPath([CallerFilePath] string path = "") => path;
}
