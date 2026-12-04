using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// CONTRACT UNDER TEST: <see cref="WorldTravelOrigins.Arrive"/>, the one fold of a traveller's way back. A crossing
/// through a door adds the door it came through; any other arrival adds nothing; landing in a world the way names ends
/// the way there, so two travellers that reached one world from two worlds hold two ways back, a return by any route
/// pops the way, and no way holds a loop. A way past <see cref="WorldTravelOrigins.MaxDepth"/> keeps its first door,
/// the way home.
/// </summary>
public sealed class TravelOriginsLawTests {
    [Fact]
    public void TwoTravellersFromTwoWorldsHoldTheirOwnWayBack() {
        var fromLab = WorldTravelOrigins.Arrive(door: "moon-door/glass", from: "lab", held: null, here: "moon");
        var fromDebug = WorldTravelOrigins.Arrive(door: "moon-door/glass", from: "debug", held: null, here: "moon");

        Assert.Equal(expected: new WorldTravelOrigin(Authority: "lab", Door: "moon-door/glass"), actual: fromLab!.Last!.Value);
        Assert.Equal(expected: new WorldTravelOrigin(Authority: "debug", Door: "moon-door/glass"), actual: fromDebug!.Last!.Value);
        // Each returns home through the origin door, and holds no way back there.
        Assert.Null(@object: WorldTravelOrigins.Arrive(door: "arrival/glass", from: "moon", held: fromLab, here: "lab"));
        Assert.Null(@object: WorldTravelOrigins.Arrive(door: "arrival/glass", from: "moon", held: fromDebug, here: "debug"));
    }

    [Fact]
    public void AnArrivalByNoDoorAddsNothing() {
        var held = WorldTravelOrigins.Arrive(door: "a/glass", from: "home", held: null, here: "moon");

        Assert.Null(@object: WorldTravelOrigins.Arrive(door: null, from: "home", held: null, here: "moon"));
        Assert.Equal(expected: held, actual: WorldTravelOrigins.Arrive(door: null, from: "moon", held: held, here: "far"));
    }

    [Fact]
    public void ReachingAWorldTheWayNamesEndsTheWayThere() {
        var way = WorldTravelOrigins.Arrive(door: "a/glass", from: "home", held: null, here: "b");

        way = WorldTravelOrigins.Arrive(door: "b/glass", from: "b", held: way, here: "c");
        way = WorldTravelOrigins.Arrive(door: "c/glass", from: "c", held: way, here: "d");

        // Walking from d straight back to b by a fixed door forgets the trip through c: the way from b is home's alone.
        var back = WorldTravelOrigins.Arrive(door: "d/glass", from: "d", held: way, here: "b");

        Assert.Equal(expected: new[] { new WorldTravelOrigin(Authority: "home", Door: "a/glass") }, actual: back!.Doors);
    }

    [Fact]
    public void ALongWayKeepsItsFirstDoor() {
        WorldTravelOrigins? way = null;

        for (var hop = 0; (hop < (WorldTravelOrigins.MaxDepth + 5)); hop++) {
            way = WorldTravelOrigins.Arrive(door: $"door-{hop}/glass", from: $"world-{hop}", held: way, here: $"world-{(hop + 1)}");
        }

        Assert.Equal(expected: WorldTravelOrigins.MaxDepth, actual: way!.Doors.Count);
        Assert.Equal(expected: "world-0", actual: way.Doors[0].Authority);
        Assert.Equal(expected: $"world-{(WorldTravelOrigins.MaxDepth + 4)}", actual: way.Last!.Value.Authority);
    }
}
