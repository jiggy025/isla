using static Isla.Interop.NativeMethods;

namespace Isla.Widgets.Inbox;

/// <summary>
/// Queries Windows 11's Quiet Hours / Do Not Disturb state via
/// <c>WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED</c>.
/// </summary>
public sealed class WindowsDoNotDisturbProvider : IDoNotDisturbProvider
{
    public bool IsDoNotDisturbActive()
    {
        try
        {
            ulong stateName = WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED;
            uint bufferSize = sizeof(int);
            int status = NtQueryWnfStateData(
                ref stateName,
                IntPtr.Zero,
                IntPtr.Zero,
                out _,
                out int profileValue,
                ref bufferSize);

            return DoNotDisturbRules.IsActive(status, bufferSize, profileValue);
        }
        catch
        {
            return false;
        }
    }
}
