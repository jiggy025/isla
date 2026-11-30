# Isla Modules & Open-Core Architecture

Isla's core application is 100% open source under the [MIT License](../LICENSE). To support community extensions and closed-source commercial add-ons (such as **Isla Pro** and **Isla Pro+**) without putting proprietary code or license checks into the public repository, Isla exposes a lightweight runtime module host.

## How Module Discovery Works

On startup, `ModuleLoader.LoadFromDirectory` scans `<app-dir>\modules\` next to `Isla.exe` for:

- Top-level plugin assemblies: `modules\<Name>.dll`
- Subfolder plugin packages (recommended when shipping private dependencies): `modules\<Name>\<Name>.dll`

Each module loads in its own `AssemblyLoadContext` using `AssemblyDependencyResolver`, while sharing host contract assemblies (`Isla`, `Isla.Hook`, `CommunityToolkit.Mvvm`, and WPF/System assemblies) from the default context so runtime type identity matches cleanly.

### Safety Guarantees

- If `modules\` does not exist or is empty, Isla starts normally with zero overhead.
- If a DLL is corrupt, incompatible, or throws during construction, `CreateWidgets`, `CreateTemplates`, or `Dispose`, the exception is written to `%APPDATA%\Isla\error.log` and the module is skipped.
- Module widget IDs can never shadow built-in `WidgetIds.DefaultOrder` widgets or another module's widget ID.
- User widget order and enabled/disabled toggles for module widgets persist automatically in `%APPDATA%\Isla\settings.json`.

## Module Contract (`Isla.Modules`)

Reference `Isla` with `<Private>false</Private>` and `<ExcludeAssets>runtime</ExcludeAssets>` so your plugin shares the host's `Isla.dll` without bundling a duplicate copy.

Implement a public class with a parameterless constructor implementing `IIslaModule`:

```csharp
using System.Windows;
using Isla.Modules;

namespace MyIslaModule;

public sealed class SampleModule : IIslaModule
{
    public string ModuleId => "community.sample";
    public string DisplayName => "Sample Pack";
    public string Version => "1.0.0";

    public IReadOnlyList<IslaModuleWidget> CreateWidgets(IslaModuleContext context)
    {
        var dataDir = context.GetModuleDataFolder(ModuleId);
        return
        [
            new IslaModuleWidget(
                Widget: new MyWidgetViewModel(dataDir),
                SettingsDisplayName: "Sample Widget",
                DefaultEnabled: true),
        ];
    }

    public ResourceDictionary? CreateTemplates() =>
        new() { Source = new Uri("pack://application:,,,/MyIslaModule;component/Templates.xaml") };

    public void Dispose() { }
}
```

### Providing WPF Views (`CreateTemplates`)

Isla resolves widget views automatically by convention using the ViewModel's runtime type name:

- `<ViewModelTypeName>.Collapsed` — compact pill content
- `<ViewModelTypeName>.Peek` — optional temporary peek banner
- `<ViewModelTypeName>.Expanded` — full interactive card inside the expanded island

Any `ResourceDictionary` returned from `CreateTemplates()` is merged into `Application.Resources` at startup, so `WidgetTemplateSelector` picks up module templates automatically alongside built-in theme brushes (`IslaBackground`, `IslaForeground`, `IslaSubtle`, `IslaTrack`).

### Optional License Status (`ILicenseStatusProvider`)

Commercial modules (such as a private `Isla.Pro` repository) can additionally implement `ILicenseStatusProvider` on their `IIslaModule` class:

```csharp
public interface ILicenseStatusProvider
{
    string PlanDisplayName { get; }
    bool IsLicensed { get; }
    string StatusSummary { get; }
    Action? ManageLicenseAction => null;
}
```

When present, **Settings → General** automatically displays the plan status and an optional **Manage** button. When no module implements `ILicenseStatusProvider`, the UI stays completely hidden.

## Bundling Private Modules into Official Releases

To build an official installer (`Isla-win-Setup.exe`) or Microsoft Store `.msix` containing private modules from a separate repository without modifying the open-source tree:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/pack-release.ps1 `
    -Version 1.1.0 `
    -ModulesDir "..\isla-pro\dist\modules" `
    -IncludeStoreMsix
```

`scripts/pack-release.ps1` copies `-ModulesDir` into `<publish>\modules\` before Velopack and MSIX packaging.
