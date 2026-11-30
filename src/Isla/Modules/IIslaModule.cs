using System.Windows;
using Isla.Settings;
using Isla.Widgets;
using Isla.Widgets.ClockBattery;

namespace Isla.Modules;

/// <summary>
/// A widget contributed by an external or commercial Isla module (e.g. Isla Pro).
/// </summary>
public sealed record IslaModuleWidget(
    IWidget Widget,
    string SettingsDisplayName,
    bool DefaultEnabled = true);

/// <summary>
/// Host services provided to a module when Isla initializes it.
/// </summary>
public sealed class IslaModuleContext
{
    public IslaModuleContext(
        string settingsFolder,
        Func<AppSettings> getSettings,
        IClock clock,
        ErrorLog errorLog,
        Func<bool> alertSoundEnabled,
        Action requestSaveSettings)
    {
        SettingsFolder = settingsFolder;
        GetSettings = getSettings;
        Clock = clock;
        ErrorLog = errorLog;
        AlertSoundEnabled = alertSoundEnabled;
        RequestSaveSettings = requestSaveSettings;
    }

    /// <summary>Root Isla data folder (typically <c>%APPDATA%\Isla</c>).</summary>
    public string SettingsFolder { get; }

    /// <summary>Returns the active <see cref="AppSettings"/> snapshot.</summary>
    public Func<AppSettings> GetSettings { get; }

    /// <summary>Host clock abstraction.</summary>
    public IClock Clock { get; }

    /// <summary>Host error log (<c>error.log</c>).</summary>
    public ErrorLog ErrorLog { get; }

    /// <summary>Returns whether the user has alert sounds enabled.</summary>
    public Func<bool> AlertSoundEnabled { get; }

    /// <summary>Requests that the host persist the current settings to disk.</summary>
    public Action RequestSaveSettings { get; }

    /// <summary>
    /// Returns a dedicated per-module subfolder under <c>%APPDATA%\Isla\modules\&lt;moduleId&gt;</c>
    /// for storing module-specific settings or cache files without polluting core <c>settings.json</c>.
    /// </summary>
    public string GetModuleDataFolder(string moduleId)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safeName = string.IsNullOrWhiteSpace(moduleId)
            ? "module"
            : new string(moduleId.Trim().Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return Path.Combine(SettingsFolder, "modules", safeName);
    }
}

/// <summary>
/// Extension point for optional out-of-tree modules (community plugins or closed-source Isla Pro packs).
/// Modules are discovered from <c>modules\&lt;Name&gt;.dll</c> or <c>modules\&lt;Name&gt;\&lt;Name&gt;.dll</c>
/// next to <c>Isla.exe</c>.
/// </summary>
public interface IIslaModule : IDisposable
{
    /// <summary>Stable unique module identifier, e.g. <c>isla.pro</c> or <c>community.weather</c>.</summary>
    string ModuleId { get; }

    /// <summary>Human-readable module name.</summary>
    string DisplayName { get; }

    /// <summary>Semantic version string, e.g. <c>1.0.0</c>.</summary>
    string Version { get; }

    /// <summary>Creates the widgets contributed by this module.</summary>
    IReadOnlyList<IslaModuleWidget> CreateWidgets(IslaModuleContext context);

    /// <summary>
    /// Optional WPF <see cref="ResourceDictionary"/> containing DataTemplates keyed as
    /// <c>&lt;ViewModelTypeName&gt;.Collapsed</c>, <c>.Peek</c>, and <c>.Expanded</c>.
    /// Merged into <see cref="Application.Resources"/> at startup.
    /// </summary>
    ResourceDictionary? CreateTemplates();
}

/// <summary>
/// Optional interface implemented by commercial modules (such as Isla Pro / Pro+) so Settings
/// can display plan status and a manage/activate action without embedding any licensing logic
/// in the open-source core.
/// </summary>
public interface ILicenseStatusProvider
{
    string PlanDisplayName { get; }
    bool IsLicensed { get; }
    string StatusSummary { get; }
    Action? ManageLicenseAction => null;
}
