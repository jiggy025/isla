namespace Isla.Widgets.Inbox;

/// <summary>
/// Validates AppUserModelIds before passing them to Explorer's <c>shell:AppsFolder</c>.
/// </summary>
public static class NotificationAppLauncher
{
    public static string? BuildShellTarget(string? appUserModelId)
    {
        if (string.IsNullOrWhiteSpace(appUserModelId))
        {
            return null;
        }

        foreach (char c in appUserModelId)
        {
            if (char.IsControl(c))
            {
                return null;
            }
        }

        if (appUserModelId.Contains('"') || appUserModelId.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        string trimmed = appUserModelId.Trim();
        return trimmed.Length == 0 ? null : $"shell:AppsFolder\\{trimmed}";
    }
}
