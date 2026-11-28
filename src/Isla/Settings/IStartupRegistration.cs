using Microsoft.Win32;

namespace Isla.Settings;

/// <summary>"Start with Windows": whether Isla launches when you sign in.</summary>
public interface IStartupRegistration
{
    bool IsEnabled { get; }
    void SetEnabled(bool enabled);
}

/// <summary>
/// Uses the per-user "Run" key in the registry
/// (HKCU\Software\Microsoft\Windows\CurrentVersion\Run): every value there is a
/// program Windows starts at sign-in. No admin rights needed.
/// <para>
/// The registry itself is the source of truth (not settings.json), so the
/// checkbox stays honest if another tool edits the list or Isla is moved.
/// </para>
/// </summary>
public sealed class RegistryStartupRegistration : IStartupRegistration
{
    private const string ValueName = "Isla";

    private readonly RegistryKey root;
    private readonly string runKeyPath;
    private readonly string exePath;

    public RegistryStartupRegistration()
        : this(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", Environment.ProcessPath ?? "")
    {
    }

    public RegistryStartupRegistration(RegistryKey root, string runKeyPath, string exePath)
    {
        this.root = root;
        this.runKeyPath = runKeyPath;
        this.exePath = exePath;
    }

    /// <summary>True only if the entry exists AND points at this copy of Isla.</summary>
    public bool IsEnabled
    {
        get
        {
            using var key = root.OpenSubKey(runKeyPath);
            var value = key?.GetValue(ValueName) as string;
            return value is not null
                && string.Equals(value.Trim().Trim('"'), exePath, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void SetEnabled(bool enabled)
    {
        using var key = root.CreateSubKey(runKeyPath);
        if (enabled)
        {
            // Quoted, so a path with spaces ("C:\Program Files\...") still works.
            key.SetValue(ValueName, $"\"{exePath}\"");
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
