namespace Isla.Widgets;

/// <summary>
/// Who gets the collapsed pill when several widgets are active (spec 5.3):
/// Claude Code "needs you" > running timer > playing media > clock.
/// Values are spaced out so new widgets can slot in between.
/// </summary>
public static class WidgetPriority
{
    public const int ClaudeNeedsYou = 100;
    public const int Timer = 80;
    public const int Media = 60;
    public const int Clock = 10;
    public const int Never = 0;
}
