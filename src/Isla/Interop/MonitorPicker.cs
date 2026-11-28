namespace Isla.Interop;

/// <summary>Chooses which monitor the island lives on.</summary>
public static class MonitorPicker
{
    /// <summary>
    /// The saved monitor if it's still connected, otherwise the primary one
    /// (so unplugging a screen never leaves the island somewhere invisible).
    /// </summary>
    public static MonitorInfo Pick(IReadOnlyList<MonitorInfo> monitors, string? preferredDeviceName)
    {
        if (preferredDeviceName is not null)
        {
            foreach (var m in monitors)
            {
                if (string.Equals(m.DeviceName, preferredDeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    return m;
                }
            }
        }

        foreach (var m in monitors)
        {
            if (m.IsPrimary)
            {
                return m;
            }
        }

        return monitors[0];
    }
}
