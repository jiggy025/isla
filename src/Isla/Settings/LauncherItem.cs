namespace Isla.Settings;

/// <summary>One pinned shortcut in the Launcher widget: an app, file, folder or URL.</summary>
public sealed class LauncherItem
{
    public string Name { get; init; } = "";

    /// <summary>Path to an exe/file/folder, or an http(s) URL.</summary>
    public string Target { get; init; } = "";

    /// <summary>Optional command-line arguments (only used for programs).</summary>
    public string? Arguments { get; init; }
}
