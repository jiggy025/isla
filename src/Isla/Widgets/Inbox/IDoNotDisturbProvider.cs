namespace Isla.Widgets.Inbox;

/// <summary>
/// Reports whether Windows Do Not Disturb / Quiet Hours is currently active.
/// </summary>
public interface IDoNotDisturbProvider
{
    bool IsDoNotDisturbActive();
}

/// <summary>
/// Pure decision logic for interpreting Windows' Quiet Hours WNF state.
/// Kept separate from Win32 P/Invoke so it can be unit-tested directly.
/// </summary>
public static class DoNotDisturbRules
{
    private const int StatusSuccess = 0;

    public static bool IsActive(int ntStatus, uint bufferSize, int profileValue) =>
        ntStatus == StatusSuccess && bufferSize >= sizeof(int) && profileValue > 0;
}
