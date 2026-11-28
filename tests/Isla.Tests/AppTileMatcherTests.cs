using Isla.Widgets.General;

namespace Isla.Tests;

public class AppTileMatcherTests
{
    [Theory]
    [InlineData("Discord", null, null, "discord")]
    [InlineData("Discord.exe", null, "Discord", "discord")]
    [InlineData("Discord Updater", "com.squirrel.Discord.Discord", "Discord", "discord")]
    [InlineData(null, "com.squirrel.Discord.Discord", null, "discord")]
    [InlineData("Visual Studio Code", null, "Code", "vscode")]
    [InlineData(null, "Microsoft.VisualStudioCode", "Code.exe", "vscode")]
    [InlineData("VS Code", null, null, "vscode")]
    [InlineData("Google Chrome", null, "chrome.exe", "chrome")]
    [InlineData(null, "Chrome", "chrome", "chrome")]
    [InlineData("Microsoft Edge", null, "msedge.exe", "edge")]
    [InlineData(null, "MSEdge", "msedge", "edge")]
    [InlineData("Windows Terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", "WindowsTerminal", "windowsterminal")]
    [InlineData(null, "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", null, "windowsterminal")]
    [InlineData(null, null, "wt.exe", "windowsterminal")]
    [InlineData("Claude Code", null, "claude", "claude")]
    [InlineData("Claude", null, "claude.exe", "claude")]
    [InlineData("Microsoft Teams", "MSTeams_8wekyb3d8bbwe!MSTeams", "ms-teams", "teams")]
    [InlineData("Teams", null, "ms-teams.exe", "teams")]
    [InlineData("File Explorer", null, "explorer.exe", "explorer")]
    [InlineData("Mozilla Firefox", null, "firefox", "firefox")]
    [InlineData("Brave Browser", null, "brave.exe", "brave")]
    [InlineData("Telegram Desktop", null, "Telegram", "telegram")]
    [InlineData("Slack", null, "slack.exe", "slack")]
    [InlineData("Spotify", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify", "spotify")]
    [InlineData("Cursor", null, "Cursor.exe", "cursor")]
    [InlineData("Antigravity", null, "Antigravity", "antigravity")]
    [InlineData("Orca", null, "orca.exe", "orca")]
    [InlineData("WhatsApp", null, "WhatsApp", "whatsapp")]
    [InlineData("Messenger", null, "Messenger", "messenger")]
    [InlineData("Notepad", null, "notepad.exe", "notepad")]
    [InlineData("Notion", null, "Notion", "notion")]
    [InlineData("Obsidian", null, "Obsidian.exe", "obsidian")]
    public void CanonicalKey_collapses_common_exe_display_and_aumid_variants(
        string? appName,
        string? aumid,
        string? processName,
        string expected)
    {
        Assert.Equal(expected, AppTileMatcher.CanonicalKey(appName, aumid, processName));
    }

    [Theory]
    [InlineData(null, "Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!https://www.facebook.com/", null, "edge")]
    [InlineData("Microsoft Edge", "Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!https://www.facebook.com/", null, "edge")]
    [InlineData("Messenger", "Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!https://www.messenger.com/", null, "edge")]
    [InlineData(null, "Microsoft.MicrosoftEdge.Stable_8wekyb3d8bbwe!chrome-extension://abcdefghijklmnop/", null, "edge")]
    [InlineData(null, "OpenAI.Codex_2p2nqsd0c76g0!App", null, "codex")]
    [InlineData("Codex", "OpenAI.Codex_2p2nqsd0c76g0!App", "Codex.exe", "codex")]
    [InlineData(null, "OpenClaw.Companion", null, "openclaw")]
    [InlineData(null, "ThunderbirdToast-D78BF5DD33499EC2", null, "thunderbird")]
    [InlineData(null, "Spotify.desktop.client", null, "spotify")]
    [InlineData(null, "electron.app.Antigravity", null, "antigravity")]
    [InlineData(null, "com.squirrel.AnthropicClaude.claude", null, "claude")]
    [InlineData(null, "com.stablyai.orca", null, "orca")]
    public void CanonicalKey_collapses_edge_web_push_codex_openclaw_and_thunderbird(
        string? appName,
        string? aumid,
        string? processName,
        string expected)
    {
        Assert.Equal(expected, AppTileMatcher.CanonicalKey(appName, aumid, processName));
    }

    [Theory]
    [InlineData("My Custom App!", null, null, "mycustomapp")]
    [InlineData(null, "Contoso.MyApp_8wekyb3d8bbwe!App", null, "myapp")]
    [InlineData("App", "Contoso.MyApp_8wekyb3d8bbwe!App", null, "myapp")]
    [InlineData("Notification", "Contoso.MyApp_8wekyb3d8bbwe!App", null, "myapp")]
    [InlineData(null, "Vendor.CoolTool.exe", null, "cooltool")]
    [InlineData(null, null, "custom-tool.exe", "customtool")]
    [InlineData(null, null, null, "app")]
    [InlineData("", "", "", "app")]
    [InlineData("   ", "---", "...", "app")]
    public void CanonicalKey_handles_unknown_apps_and_empty_inputs(
        string? appName,
        string? aumid,
        string? processName,
        string expected)
    {
        Assert.Equal(expected, AppTileMatcher.CanonicalKey(appName, aumid, processName));
    }

    [Theory]
    [InlineData("Visual Studio Code", "Visual Studio Code", "Code", "VS Code")]
    [InlineData(null, null, "Code.exe", "VS Code")]
    [InlineData("Microsoft Edge", "Microsoft Edge", "msedge", "Edge")]
    [InlineData("Windows Terminal", "Windows Terminal", "WindowsTerminal", "Terminal")]
    [InlineData(null, null, "wt", "Terminal")]
    [InlineData("Google Chrome", "Google Chrome", "chrome", "Chrome")]
    [InlineData("Windows Explorer", "Microsoft Windows", "explorer", "Explorer")]
    [InlineData("Discord", "Discord", "Discord", "Discord")]
    [InlineData("Claude", "Claude", "claude", "Claude")]
    [InlineData("  Acme Studio  ", "Acme Product", "acme", "Acme Studio")]
    [InlineData("   ", "  Acme Product  ", "acme", "Acme Product")]
    [InlineData(null, "", "acme.exe", "acme")]
    [InlineData(null, null, "custom_app", "custom_app")]
    public void FriendlyName_cleans_common_exes_and_falls_back(
        string? fileDescription,
        string? productName,
        string processName,
        string expected)
    {
        Assert.Equal(expected, AppTileMatcher.FriendlyName(fileDescription, productName, processName));
    }

    [Theory]
    [InlineData("claude", true)]
    [InlineData("Claude.exe", true)]
    [InlineData("WindowsTerminal", true)]
    [InlineData("windowsterminal.exe", true)]
    [InlineData("wt", true)]
    [InlineData("WT.EXE", true)]
    [InlineData("Code", true)]
    [InlineData("code.exe", true)]
    [InlineData("Cursor", true)]
    [InlineData("Antigravity", true)]
    [InlineData("Orca", true)]
    [InlineData("PowerShell.exe", true)]
    [InlineData("pwsh", true)]
    [InlineData("CMD.EXE", true)]
    [InlineData("chrome", false)]
    [InlineData("Discord", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsClaudeHost_matches_known_hosts_case_insensitively(string? processName, bool expected)
    {
        Assert.Equal(expected, AppTileMatcher.IsClaudeHost(processName));
    }

    [Theory]
    [InlineData(-3, "")]
    [InlineData(0, "")]
    [InlineData(1, "1")]
    [InlineData(5, "5")]
    [InlineData(9, "9")]
    [InlineData(10, "9+")]
    [InlineData(99, "9+")]
    public void FormatBadge_formats_counts_and_caps_at_9_plus(int count, string expected)
    {
        Assert.Equal(expected, AppTileMatcher.FormatBadge(count));
    }
}
