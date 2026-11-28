using WinPower = Windows.System.Power; // alias: WinRT also has a type named BatteryStatus

namespace Isla.Widgets.ClockBattery;

/// <summary>
/// Reads the real battery through the WinRT PowerManager API. This is an
/// "adapter": it converts Windows' types into our simple <see cref="BatteryStatus"/>
/// so the rest of the app never touches WinRT directly.
/// Events fire on a background thread; App marshals them to the UI thread.
/// </summary>
public sealed class PowerManagerBatteryProvider : IBatteryProvider
{
    public PowerManagerBatteryProvider()
    {
        WinPower.PowerManager.RemainingChargePercentChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        WinPower.PowerManager.BatteryStatusChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        WinPower.PowerManager.PowerSupplyStatusChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? Changed;

    public BatteryStatus GetStatus()
    {
        var state = WinPower.PowerManager.BatteryStatus;
        if (state == WinPower.BatteryStatus.NotPresent)
        {
            return new BatteryStatus(false, 0, false, null);
        }

        var remaining = WinPower.PowerManager.RemainingDischargeTime;
        // Windows reports a huge value when it doesn't know yet (e.g. just unplugged).
        TimeSpan? known = remaining > TimeSpan.FromHours(24) ? null : remaining;

        return new BatteryStatus(
            HasBattery: true,
            Percent: WinPower.PowerManager.RemainingChargePercent,
            IsCharging: state == WinPower.BatteryStatus.Charging,
            Remaining: known);
    }
}
