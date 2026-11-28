namespace Isla.Tests;

public class SmokeTests
{
    [Fact]
    public void Isla_assembly_loads() =>
        Assert.Equal("Isla", typeof(Isla.App).Assembly.GetName().Name);
}
