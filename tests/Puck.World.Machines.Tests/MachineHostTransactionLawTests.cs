using Xunit;

namespace Puck.World.Machines.Tests;

/// <summary>
/// CONTRACT UNDER TEST: the machine catalog registers the screen-machine engines and the cartridge compilers of those
/// that have one.
/// </summary>
public sealed class MachineHostTransactionLawTests {
    [Fact]
    public void WorldMachineCatalog_ExposesEnginesAndContentProviders() {
        var catalog = TestMachines.Catalog();

        Assert.True(condition: catalog.IsRegistered(engineId: "gaming-brick"));
        Assert.True(condition: catalog.IsRegistered(engineId: "advanced-gaming-brick"));
        Assert.True(condition: catalog.IsRegistered(engineId: "tune-instrument"));
        Assert.False(condition: catalog.IsRegistered(engineId: "unknown-xyz"));

        Assert.True(condition: catalog.ContentProviders.ContainsKey(key: "gaming-brick"));
        Assert.True(condition: catalog.ContentProviders.ContainsKey(key: "advanced-gaming-brick"));
        Assert.False(condition: catalog.ContentProviders.ContainsKey(key: "tune-instrument"));

        Assert.True(condition: TestMachines.Catalog().ContentProviders.ContainsKey(key: "gaming-brick"));
        Assert.True(condition: TestMachines.Catalog().ContentProviders.ContainsKey(key: "advanced-gaming-brick"));
        Assert.False(condition: TestMachines.Catalog().ContentProviders.ContainsKey(key: "tune-instrument"));
    }
}
