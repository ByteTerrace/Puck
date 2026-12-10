namespace Puck.World.Server;

public sealed partial class WorldRuleHost {
    /// <inheritdoc/>
    /// <remarks>The occupant's index and admission generation, so a new occupant of the same body (a peer readmitted)
    /// moves the version as a different body does; the engagement and population answer it, as they answer a chair's
    /// holder.</remarks>
    public Fact Read(PrincipalOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        var body = ResolveBodyRef(bodyRef: operand.Body);

        return Fact.Finite(
            kind: CellKind.Int,
            value: ((body < 0) ? 0L : ((((long)body + 1L) << 32) | (uint)Host.Population.OccupantPrincipal(index: body).Generation))
        );
    }
    /// <inheritdoc/>
    public Resolved<string> ReadName(PrincipalOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        var body = ResolveBodyRef(bodyRef: operand.Body);

        return Resolved<string>.Named(value: ((body < 0) ? string.Empty : Host.Population.OccupantPrincipal(index: body).Describe()));
    }
}
