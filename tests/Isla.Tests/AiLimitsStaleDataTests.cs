using Isla.Hook;
using Isla.Settings;
using Isla.Widgets.AiLimits;

namespace Isla.Tests;

/// <summary>
/// Cached limits stay on the card, but the card must say when they are old or when the
/// CLI is signed out, instead of showing two-day-old numbers as if they were current.
/// </summary>
public sealed class AiLimitsStaleDataTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "IslaStaleLimits", Guid.NewGuid().ToString("N"));
    private readonly string cachePath;
    private readonly DateTimeOffset now = new(2026, 12, 3, 2, 22, 0, TimeSpan.Zero);

    public AiLimitsStaleDataTests()
    {
        Directory.CreateDirectory(dir);
        cachePath = Path.Combine(dir, "ai-limits-cache.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private void CacheClaudeData(DateTimeOffset updatedAt) =>
        AiLimitsCacheStore.Upsert(cachePath, new StatusLineLimitSnapshot(
            "claude",
            "Pro",
            new StatusLineLimitWindow(88, now.AddHours(3)),
            new StatusLineLimitWindow(24, now.AddDays(4)),
            updatedAt));

    private AiProviderSnapshot Read(bool? loggedIn) =>
        new StatusLineCacheUsageProvider("claude", "Claude", () => new AiLimitsSettings(),
                cachePath: cachePath, isAuthLoggedIn: _ => loggedIn)
            .ReadSnapshots(now).Single();

    [Fact]
    public void Signed_out_keeps_the_numbers_but_says_so_and_offers_sign_in()
    {
        CacheClaudeData(now.AddDays(-2));

        var card = Read(loggedIn: false);

        Assert.True(card.HasData);
        Assert.Equal("Signed out · data from 2d ago", card.StatusHint);
        Assert.Equal("Sign in", card.ActionLabel);
        Assert.Equal(AiProviderActionKind.SignInCli, card.ActionKind);
    }

    [Fact]
    public void Old_data_while_signed_in_shows_its_age()
    {
        CacheClaudeData(now.AddDays(-2));

        var card = Read(loggedIn: true);

        Assert.True(card.HasData);
        Assert.Equal("From 2d ago", card.StatusHint);
        Assert.Equal(AiProviderActionKind.None, card.ActionKind);
    }

    [Fact]
    public void Fresh_data_has_no_label()
    {
        CacheClaudeData(now.AddMinutes(-10));

        var card = Read(loggedIn: true);

        Assert.Null(card.StatusHint);
        Assert.Equal(AiProviderActionKind.None, card.ActionKind);
    }
}
