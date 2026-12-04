using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World.Server;

public static partial class WorldAuthorityCheckpointCodec {
    /// <summary>Returns whether a crossing record and a checkpoint can carry a principal: the World principal, or one
    /// whose kind has a live wire value. A door that keeps a principal it will later write checks it here first, since
    /// the writer throws for any other.</summary>
    /// <param name="principal">The principal to carry.</param>
    /// <returns><see langword="true"/> when the principal can be written.</returns>
    public static bool CarriesPrincipal(Principal principal) =>
        ((principal == Principal.World) || WorldGrantWire.TryToWire(value: principal.Kind, wire: out _));
}
