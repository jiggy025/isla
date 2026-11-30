using System.Reflection;
using System.Runtime.Loader;
using System.Windows;
using Isla.Settings;
using Isla.Widgets;

namespace Isla.Modules;

/// <summary>Metadata and active artifacts for a successfully initialized module.</summary>
public sealed record LoadedModule(
    string ModuleId,
    string DisplayName,
    string Version,
    string? AssemblyPath,
    IIslaModule Instance,
    IReadOnlyList<IslaModuleWidget> Widgets,
    ResourceDictionary? Templates);

/// <summary>
/// Holds all loaded out-of-tree modules and exposes their widgets, templates, and optional
/// license status provider to the host application.
/// </summary>
public sealed class ModuleHost : IDisposable
{
    private readonly ErrorLog? errorLog;
    private bool disposed;

    public static ModuleHost Empty { get; } = new([], null);

    internal ModuleHost(IReadOnlyList<LoadedModule> modules, ErrorLog? errorLog)
    {
        this.errorLog = errorLog;
        Modules = modules;

        var moduleWidgets = new List<IslaModuleWidget>();
        var allWidgets = new List<IWidget>();
        var descriptors = new List<ModuleWidgetDescriptor>();
        var displayNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var templates = new List<ResourceDictionary>();
        ILicenseStatusProvider? license = null;

        foreach (var mod in modules)
        {
            if (license is null && mod.Instance is ILicenseStatusProvider provider)
            {
                license = provider;
            }

            if (mod.Templates is not null)
            {
                templates.Add(mod.Templates);
            }

            foreach (var mw in mod.Widgets)
            {
                moduleWidgets.Add(mw);
                allWidgets.Add(mw.Widget);
                descriptors.Add(new ModuleWidgetDescriptor(mw.Widget.Id, mw.DefaultEnabled));
                displayNames[mw.Widget.Id] = string.IsNullOrWhiteSpace(mw.SettingsDisplayName)
                    ? mw.Widget.Title
                    : mw.SettingsDisplayName.Trim();
            }
        }

        ModuleWidgets = moduleWidgets;
        AllWidgets = allWidgets;
        WidgetDescriptors = descriptors;
        WidgetDisplayNames = displayNames;
        Templates = templates;
        LicenseProvider = license;
    }

    public IReadOnlyList<LoadedModule> Modules { get; }
    public IReadOnlyList<IslaModuleWidget> ModuleWidgets { get; }
    public IReadOnlyList<IWidget> AllWidgets { get; }
    public IReadOnlyList<ModuleWidgetDescriptor> WidgetDescriptors { get; }
    public IReadOnlyDictionary<string, string> WidgetDisplayNames { get; }
    public IReadOnlyList<ResourceDictionary> Templates { get; }
    public ILicenseStatusProvider? LicenseProvider { get; }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;

        foreach (var mod in Modules)
        {
            try
            {
                mod.Instance.Dispose();
            }
            catch (Exception ex)
            {
                errorLog?.Append(ex);
            }
        }
    }
}

/// <summary>
/// Discovers, isolates, and initializes <see cref="IIslaModule"/> plugins.
/// A broken, corrupt, or throwing module is logged to <see cref="ErrorLog"/> and skipped
/// so it can never prevent the open-source core from starting.
/// </summary>
public static class ModuleLoader
{
    public static string DefaultModulesDirectory =>
        Path.Combine(AppContext.BaseDirectory, "modules");

    /// <summary>Initializes an explicit sequence of module instances (primarily for tests or built-in registration).</summary>
    public static ModuleHost LoadFromInstances(IEnumerable<IIslaModule> modules, IslaModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(context);

        var entries = modules
            .Where(m => m is not null)
            .Select(m => (Module: m, AssemblyPath: (string?)null));
        return InitializeModules(entries, context);
    }

    /// <summary>
    /// Scans <paramref name="modulesDir"/> for candidate plugin DLLs:
    /// <list type="bullet">
    /// <item><c>&lt;modulesDir&gt;\*.dll</c></item>
    /// <item><c>&lt;modulesDir&gt;\&lt;Folder&gt;\&lt;Folder&gt;.dll</c></item>
    /// </list>
    /// Missing, empty, or corrupt directories/files never throw.
    /// </summary>
    public static ModuleHost LoadFromDirectory(string modulesDir, IslaModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrWhiteSpace(modulesDir) || !Directory.Exists(modulesDir))
        {
            return new ModuleHost([], context.ErrorLog);
        }

        var candidatePaths = new List<string>();
        try
        {
            candidatePaths.AddRange(
                Directory.EnumerateFiles(modulesDir, "*.dll", SearchOption.TopDirectoryOnly)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase));

            foreach (var subDir in Directory.EnumerateDirectories(modulesDir)
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var folderName = Path.GetFileName(subDir);
                var entryDll = Path.Combine(subDir, folderName + ".dll");
                if (File.Exists(entryDll))
                {
                    candidatePaths.Add(entryDll);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.ErrorLog.Append(ex);
            return new ModuleHost([], context.ErrorLog);
        }

        var discovered = new List<(IIslaModule Module, string? AssemblyPath)>();
        foreach (var dllPath in candidatePaths)
        {
            var fileName = Path.GetFileName(dllPath);
            if (fileName.Equals("Isla.dll", StringComparison.OrdinalIgnoreCase)
                || fileName.Equals("Isla.Hook.dll", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                var alc = new ModuleAssemblyLoadContext(dllPath);
                var assembly = alc.LoadFromAssemblyPath(Path.GetFullPath(dllPath));

                foreach (var type in GetLoadableTypes(assembly, context.ErrorLog))
                {
                    if (!type.IsClass || type.IsAbstract || !type.IsPublic)
                    {
                        continue;
                    }
                    if (!typeof(IIslaModule).IsAssignableFrom(type))
                    {
                        continue;
                    }
                    if (type.GetConstructor(Type.EmptyTypes) is null)
                    {
                        continue;
                    }

                    try
                    {
                        if (Activator.CreateInstance(type) is IIslaModule instance)
                        {
                            discovered.Add((instance, dllPath));
                        }
                    }
                    catch (Exception ex)
                    {
                        context.ErrorLog.Append(ex);
                    }
                }
            }
            catch (Exception ex)
            {
                context.ErrorLog.Append(ex);
            }
        }

        return InitializeModules(discovered, context);
    }

    private static ModuleHost InitializeModules(
        IEnumerable<(IIslaModule Module, string? AssemblyPath)> entries,
        IslaModuleContext context)
    {
        var loaded = new List<LoadedModule>();
        var seenModules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reservedWidgetIds = new HashSet<string>(WidgetIds.DefaultOrder, StringComparer.Ordinal);

        foreach (var (module, assemblyPath) in entries)
        {
            string moduleId;
            string displayName;
            string version;
            try
            {
                moduleId = (module.ModuleId ?? "").Trim();
                displayName = string.IsNullOrWhiteSpace(module.DisplayName) ? moduleId : module.DisplayName.Trim();
                version = string.IsNullOrWhiteSpace(module.Version) ? "0.0.0" : module.Version.Trim();
            }
            catch (Exception ex)
            {
                context.ErrorLog.Append(ex);
                TryDispose(module, context.ErrorLog);
                continue;
            }

            if (moduleId.Length == 0 || !seenModules.Add(moduleId))
            {
                TryDispose(module, context.ErrorLog);
                continue;
            }

            IReadOnlyList<IslaModuleWidget> createdWidgets;
            ResourceDictionary? templates;
            try
            {
                createdWidgets = module.CreateWidgets(context) ?? [];
                templates = module.CreateTemplates();
            }
            catch (Exception ex)
            {
                context.ErrorLog.Append(ex);
                TryDispose(module, context.ErrorLog);
                continue;
            }

            var acceptedWidgets = new List<IslaModuleWidget>();
            foreach (var item in createdWidgets)
            {
                if (item?.Widget is null || string.IsNullOrWhiteSpace(item.Widget.Id))
                {
                    continue;
                }
                if (!reservedWidgetIds.Add(item.Widget.Id))
                {
                    // Never allow a module to shadow a built-in widget or an already-loaded module widget.
                    continue;
                }
                acceptedWidgets.Add(item);
            }

            loaded.Add(new LoadedModule(
                moduleId,
                displayName,
                version,
                assemblyPath,
                module,
                acceptedWidgets,
                templates));
        }

        return new ModuleHost(loaded, context.ErrorLog);
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly, ErrorLog errorLog)
    {
        try
        {
            return assembly.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            errorLog.Append(ex);
            return ex.Types.Where(t => t is not null)!;
        }
    }

    private static void TryDispose(IIslaModule module, ErrorLog errorLog)
    {
        try
        {
            module.Dispose();
        }
        catch (Exception ex)
        {
            errorLog.Append(ex);
        }
    }

    /// <summary>
    /// Isolates plugin-private dependencies while delegating shared host and framework assemblies
    /// to <see cref="AssemblyLoadContext.Default"/> so interface/type identity matches across the boundary.
    /// </summary>
    private sealed class ModuleAssemblyLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver resolver;

        public ModuleAssemblyLoadContext(string pluginPath)
            : base(name: Path.GetFileNameWithoutExtension(pluginPath), isCollectible: false)
        {
            resolver = new AssemblyDependencyResolver(pluginPath);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var name = assemblyName.Name;
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            // Share host contract, MVVM toolkit, and any already-loaded default context assembly
            // so IIslaModule, IWidget, and WPF types keep exact identity.
            if (name.Equals("Isla", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Isla.Hook", StringComparison.OrdinalIgnoreCase)
                || name.Equals("CommunityToolkit.Mvvm", StringComparison.OrdinalIgnoreCase)
                || Default.Assemblies.Any(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            var resolved = resolver.ResolveAssemblyToPath(assemblyName);
            return resolved is not null ? LoadFromAssemblyPath(resolved) : null;
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName)
        {
            var resolved = resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return resolved is not null ? LoadUnmanagedDllFromPath(resolved) : nint.Zero;
        }
    }
}
