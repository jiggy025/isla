namespace Isla.Tests;

public class LookupCacheTests
{
    [Fact]
    public void Memoize_calls_the_lookup_once_per_key_including_misses()
    {
        var calls = new List<string>();
        var cached = LookupCache.Memoize<string>(key =>
        {
            calls.Add(key);
            return key == "known" ? "icon" : null;
        });

        Assert.Equal("icon", cached("known"));
        Assert.Equal("icon", cached("known"));
        Assert.Null(cached("missing"));
        Assert.Null(cached("missing")); // a miss is remembered too: don't keep asking Windows
        Assert.Equal("icon", cached("KNOWN")); // app ids are case-insensitive

        Assert.Equal(["known", "missing"], calls);
    }
}
