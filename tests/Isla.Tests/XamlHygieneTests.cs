using System.Runtime.CompilerServices;
using System.Text;

namespace Isla.Tests;

// Guards against the two ways a scripted edit of the XAML broke the UI once:
// text saved in the wrong encoding ("—" became "â€”"), and a label replaced by
// a colour resource. Scans every .xaml file in src/Isla.
public class XamlHygieneTests
{
    private static string SourceRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "src", "Isla"));

    private static IEnumerable<(string File, string Text)> XamlFiles() =>
        Directory.EnumerateFiles(SourceRoot(), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(f => (f, File.ReadAllText(f, Encoding.UTF8)));

    [Fact]
    public void Xaml_files_exist() => Assert.NotEmpty(XamlFiles());

    [Fact]
    public void No_mojibake_in_xaml()
    {
        // "Â" and "â€" are what UTF-8 punctuation looks like when misread as ANSI.
        var bad = XamlFiles().Where(x => x.Text.Contains('Â') || x.Text.Contains("â€")).Select(x => Path.GetFileName(x.File));
        Assert.Empty(bad);
    }

    [Fact]
    public void No_label_points_at_a_colour_resource()
    {
        var bad = XamlFiles()
            .Where(x => x.Text.Contains("Content=\"{DynamicResource Isla") || x.Text.Contains("Text=\"{DynamicResource Isla")
                        || x.Text.Contains("Header=\"{DynamicResource Isla"))
            .Select(x => Path.GetFileName(x.File));
        Assert.Empty(bad);
    }

    [Fact]
    public void SharedStyles_defines_theme_aware_slim_scrollbar_style()
    {
        var sharedPath = Path.Combine(SourceRoot(), "Island", "SharedStyles.xaml");
        var text = File.ReadAllText(sharedPath, Encoding.UTF8);

        Assert.Contains("TargetType=\"ScrollBar\"", text);
        Assert.Contains("PART_Track", text);
        Assert.Contains("{DynamicResource IslaForeground}", text);
    }

    [Fact]
    public void IslandWindow_places_settings_gear_in_expanded_header()
    {
        var islandPath = Path.Combine(SourceRoot(), "Island", "IslandWindow.xaml");
        var text = File.ReadAllText(islandPath, Encoding.UTF8);

        Assert.Contains("x:Name=\"SettingsButton\"", text);
        Assert.Contains("OnOpenSettingsClick", text);
    }

    [Fact]
    public void NowPlayingCollapsedView_defines_four_beat_bars_with_foreground_fallback()
    {
        var path = Path.Combine(SourceRoot(), "Widgets", "NowPlaying", "NowPlayingCollapsedView.xaml");
        var text = File.ReadAllText(path, Encoding.UTF8);

        Assert.Contains("x:Name=\"Bar0\"", text);
        Assert.Contains("x:Name=\"Bar1\"", text);
        Assert.Contains("x:Name=\"Bar2\"", text);
        Assert.Contains("x:Name=\"Bar3\"", text);
        Assert.Contains("AccentBrush", text);
        Assert.Contains("{DynamicResource IslaForeground}", text);
    }

    [Fact]
    public void IslandWindow_exposes_ExpandedHeader_drag_bar()
    {
        var islandPath = Path.Combine(SourceRoot(), "Island", "IslandWindow.xaml");
        var text = File.ReadAllText(islandPath, Encoding.UTF8);

        Assert.Contains("x:Name=\"ExpandedHeader\"", text);
    }

    [Fact]
    public void IslandWindow_defines_liquid_bridge_and_pill_transforms()
    {
        var islandPath = Path.Combine(SourceRoot(), "Island", "IslandWindow.xaml");
        var text = File.ReadAllText(islandPath, Encoding.UTF8);

        Assert.Contains("x:Name=\"LiquidBridge\"", text);
        Assert.Contains("x:Name=\"PillScale\"", text);
        Assert.Contains("x:Name=\"PillSkew\"", text);
        Assert.Contains("x:Name=\"PillTranslate\"", text);
    }

    [Fact]
    public void AiLimits_views_and_widget_templates_are_registered()
    {
        var expandedPath = Path.Combine(SourceRoot(), "Widgets", "AiLimits", "AiLimitsExpandedView.xaml");
        var peekPath = Path.Combine(SourceRoot(), "Widgets", "AiLimits", "AiLimitsPeekView.xaml");
        var templatesPath = Path.Combine(SourceRoot(), "Island", "WidgetTemplates.xaml");

        Assert.True(File.Exists(expandedPath));
        Assert.True(File.Exists(peekPath));

        var templates = File.ReadAllText(templatesPath, Encoding.UTF8);
        Assert.Contains("AiLimitsWidgetViewModel.Expanded", templates);
        Assert.Contains("AiLimitsWidgetViewModel.Peek", templates);

        var expanded = File.ReadAllText(expandedPath, Encoding.UTF8);
        Assert.Contains("FiveHourFillFraction", expanded);
        Assert.Contains("WeeklyFillFraction", expanded);
        Assert.Contains("StatusHint", expanded);
        Assert.Contains("RunProviderActionCommand", expanded);
        Assert.Contains("ActionLabel", expanded);
        Assert.DoesNotContain("IncrementAgentCommand", expanded);

        var settingsPath = Path.Combine(SourceRoot(), "Settings", "SettingsWindow.xaml");
        var settingsXaml = File.ReadAllText(settingsPath, Encoding.UTF8);
        Assert.Contains("ApproveFromIsland", settingsXaml);
        Assert.Contains("Approve Claude's requests from the island", settingsXaml);
        Assert.Contains("AiShowRemainingPercent", settingsXaml);
        Assert.Contains("AiBackgroundProbeEnabled", settingsXaml);
        Assert.Contains("ShowWelcomeCommand", settingsXaml);
        Assert.Contains("ClaudeStatusLineConnected", settingsXaml);
        Assert.Contains("AntigravityStatusLineConnected", settingsXaml);
        Assert.Contains("IsClaudeCliInstalled", settingsXaml);
        Assert.Contains("IsAntigravityCliInstalled", settingsXaml);
        Assert.Contains("ClaudeStatusLineHint", settingsXaml);
        Assert.Contains("AntigravityStatusLineHint", settingsXaml);
        Assert.DoesNotContain("ClaudeDailyMillionTokens", settingsXaml);
        Assert.DoesNotContain("AntigravityDailyTurns", settingsXaml);

        var onboardingPath = Path.Combine(SourceRoot(), "Onboarding", "OnboardingWindow.xaml");
        Assert.True(File.Exists(onboardingPath));
        var onboardingXaml = File.ReadAllText(onboardingPath, Encoding.UTF8);
        Assert.Contains("UsePresetCommand", onboardingXaml);
        Assert.Contains("SelectEverydayCommand", onboardingXaml);
        Assert.Contains("SelectAiToolsCommand", onboardingXaml);
        Assert.Contains("FinishCommand", onboardingXaml);
    }
}
