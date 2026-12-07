using Puck.Maths;
using Puck.Physics;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldRuleHost {
    // Each aim's solve for one body this tick, against the document it was solved for: the facts of one firing and of
    // the tick's other rules read one solve.
    private readonly Dictionary<(int Aim, int Body), (ulong Tick, WorldDefinition Definition, WorldAimResult? Result)> m_aimSolves = [];

    // The aim a body sends this tick solved against the world's solids, or null when the aim does not hold for the body
    // or its seat sends no aim.
    private WorldAimResult? SolveAim(int aim, int body) {
        var definition = Host.Definition;

        if (m_aimSolves.TryGetValue(key: (aim, body), value: out var held) && (held.Tick == Tick) && ReferenceEquals(objA: held.Definition, objB: definition)) {
            return held.Result;
        }

        WorldAimResult? result = null;

        if ((((uint)aim) < ((uint)definition.Aims.Count)) && (definition.Aims[aim] is { } row) && (Host.Body(index: body)?.ChannelReadComposed.SourceRay is { } ray)) {
            var cells = CellsOf(body: body, definition: definition);

            if (WorldAimEvaluation.Holds(cells: in cells, probe: row)) {
                result = WorldAimEvaluation.Solve(cells: in cells, direction: ray.Direction, field: Host.Population.AimField, origin: ray.Origin, probe: row);
            }
        }

        m_aimSolves[(aim, body)] = (Tick, definition, result);
        return result;
    }
    // What a place by an aim puts down for a body: what the aim rests, else, while it rests nothing, a copy of its current
    // placement's creation where the aim lands, as a seat holding nothing copies what it last put down.
    private readonly Dictionary<(int Aim, int Body), (ulong Tick, WorldDefinition Definition, WorldAimResult? Result)> m_aimCopies = [];

    private WorldAimResult? PlaceAim(int aim, int body) {
        if (SolveAim(aim: aim, body: body) is not { } solved) {
            return null;
        }
        if (solved.Landed) {
            return solved;
        }

        var definition = Host.Definition;

        if (m_aimCopies.TryGetValue(key: (aim, body), value: out var held) && (held.Tick == Tick) && ReferenceEquals(objA: held.Definition, objB: definition)) {
            return held.Result;
        }

        WorldAimResult? copy = null;

        if ((NamedPlacement(aim: aim, body: body, definition: definition, member: static rest => rest.Current) is { } current) &&
            (Host.Body(index: body)?.ChannelReadComposed.SourceRay is { } ray) && (definition.Aims[aim] is { } row)) {
            copy = WorldAimEvaluation.Solve(cells: CellsOf(body: body, definition: definition), creation: current.PrototypeId, direction: ray.Direction, field: Host.Population.AimField, origin: ray.Origin, probe: row);
        }

        m_aimCopies[(aim, body)] = (Tick, definition, copy);
        return copy;
    }
    private WorldAimEvaluation.Cells CellsOf(WorldDefinition definition, int body) =>
        new(Body: body, Definition: definition, Reader: new WorldArenaCellReader(arena: Host.Arena, definition: definition, engineTick: EngineTick, tick: Tick));
    // The placement an aim's rest names by one of its name members, for a body.
    private WorldPlacement? NamedPlacement(WorldDefinition definition, int aim, int body, Func<WorldAimRest, string?> member) =>
        (((definition.Aims[aim]?.Rest is { } rest) && (CellsOf(body: body, definition: definition).Name(value: member(arg: rest)) is { } id))
            ? WorldDefinitionRows.FindPlacement(id: id, placements: definition.Placements)
            : null);
    // The id a placement of a creation put down now takes: its name and the first number no placement holds.
    private static string Mint(WorldDefinition definition, string creation) =>
        WorldDefinitionRows.FirstFreeId(prefix: creation, taken: id => (WorldDefinitionRows.FindPlacement(id: id, placements: definition.Placements) is not null));
    // The world's palette: the creations its placements show, in document order.
    private static List<string> Palette(WorldDefinition definition) {
        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);
        var palette = new List<string>();

        foreach (var placement in definition.Placements) {
            if ((placement is not null) && (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: placement.PrototypeId) is not null) && seen.Add(item: placement.PrototypeId)) {
                palette.Add(item: placement.PrototypeId);
            }
        }
        return palette;
    }

    /// <inheritdoc/>
    public Fact Read(WorldAimOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        var body = ResolveBodyRef(bodyRef: operand.Body);
        var definition = Host.Definition;
        var result = SolveAim(aim: operand.Aim, body: body);
        var aimed = (((result is { Hit: true, Surface.Placement: { } id }) ? WorldDefinitionRows.FindPlacement(id: id, placements: definition.Placements) : null));

        FixedQ4816 Of(bool flag) => (flag ? FixedQ4816.One : FixedQ4816.Zero);
        FixedQ4816 Frame(WorldPlacement? placement, int axis) {
            if (placement is null) { return FixedQ4816.Zero; }

            var frame = WorldDefinitionRows.ResolvedFrame(definition: definition, placement: placement);

            return axis switch {
                0 => frame.FixedPosition.X,
                1 => frame.FixedPosition.Y,
                2 => frame.FixedPosition.Z,
                3 => FixedQ4816.FromDouble(value: placement.YawDegrees),
                _ => FixedQ4816.FromDouble(value: placement.Scale),
            };
        }

        WorldPlacement? Current() => NamedPlacement(aim: operand.Aim, body: body, definition: definition, member: static rest => rest.Current);
        WorldPlacement? Reference() => NamedPlacement(aim: operand.Aim, body: body, definition: definition, member: static rest => rest.Reference);

        return Fact.Finite(value: operand.Field switch {
            WorldAimField.Hit => Of(flag: (result?.Hit ?? false)),
            WorldAimField.Landed => Of(flag: (result?.Landed ?? false)),
            WorldAimField.Placeable => Of(flag: (PlaceAim(aim: operand.Aim, body: body)?.Landed ?? false)),
            WorldAimField.X => (result?.Position.X ?? FixedQ4816.Zero),
            WorldAimField.Y => (result?.Position.Y ?? FixedQ4816.Zero),
            WorldAimField.Z => (result?.Position.Z ?? FixedQ4816.Zero),
            WorldAimField.Yaw => (result?.YawDegrees ?? FixedQ4816.Zero),
            WorldAimField.Scale => (result?.Scale ?? FixedQ4816.Zero),
            WorldAimField.Aimed => Of(flag: (aimed is not null)),
            WorldAimField.AimedYaw => Frame(axis: 3, placement: aimed),
            WorldAimField.AimedScale => Frame(axis: 4, placement: aimed),
            WorldAimField.Current => Of(flag: (Current() is not null)),
            WorldAimField.CurrentX => Frame(axis: 0, placement: Current()),
            WorldAimField.CurrentY => Frame(axis: 1, placement: Current()),
            WorldAimField.CurrentZ => Frame(axis: 2, placement: Current()),
            WorldAimField.CurrentYaw => Frame(axis: 3, placement: Current()),
            WorldAimField.CurrentScale => Frame(axis: 4, placement: Current()),
            WorldAimField.CurrentBottom => ((Current() is { } current) ? Bottom(definition: definition, placement: current) : FixedQ4816.Zero),
            WorldAimField.Reference => Of(flag: (Reference() is not null)),
            WorldAimField.ReferenceX => Frame(axis: 0, placement: Reference()),
            WorldAimField.ReferenceY => Frame(axis: 1, placement: Reference()),
            WorldAimField.ReferenceZ => Frame(axis: 2, placement: Reference()),
            _ => Frame(axis: 3, placement: Reference()),
        });
    }
    // The height of the base of a placement's material (WorldSocketMount.AddMaterial), or its origin's where it has none.
    private FixedQ4816 Bottom(WorldDefinition definition, WorldPlacement placement) {
        var boxes = (m_aimBoxes ??= []);

        boxes.Clear();
        WorldSocketMount.AddMaterial(boxes: boxes, definition: definition, row: placement);
        if (boxes.Count == 0) {
            return WorldDefinitionRows.ResolvedFrame(definition: definition, placement: placement).FixedPosition.Y;
        }

        var bottom = (boxes[0].Center.Y - boxes[0].WorldExtent.Y);

        foreach (var box in boxes) {
            bottom = FixedQ4816.Min(x: bottom, y: (box.Center.Y - box.WorldExtent.Y));
        }
        return bottom;
    }
    private List<FixedOrientedBox>? m_aimBoxes;

    /// <inheritdoc/>
    public Resolved<string> ReadName(WorldAimNameOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        var body = ResolveBodyRef(bodyRef: operand.Body);
        var definition = Host.Definition;
        var result = SolveAim(aim: operand.Aim, body: body);
        var aimed = (((result is { Hit: true, Surface.Placement: { } id }) ? WorldDefinitionRows.FindPlacement(id: id, placements: definition.Placements) : null));

        return Resolved<string>.Named(value: operand.Name switch {
            WorldAimName.Aimed => (aimed?.Id ?? string.Empty),
            WorldAimName.Creation => (aimed?.PrototypeId ?? string.Empty),
            WorldAimName.Mint => ((PlaceAim(aim: operand.Aim, body: body) is { Landed: true, Creation: { } creation }) ? Mint(creation: creation, definition: definition) : string.Empty),
            _ => Step(creation: (((uint)operand.Aim < (uint)definition.Aims.Count) && (definition.Aims[operand.Aim]?.Rest is { } rest)) ? CellsOf(body: body, definition: definition).Name(value: rest.Creation) : null,
                definition: definition, steps: ((operand.Name == WorldAimName.Next) ? 1 : -1)),
        });
    }
    // The creation a step from another reaches round the palette: from none, the first forward or the last back.
    private static string Step(WorldDefinition definition, string? creation, int steps) {
        var palette = Palette(definition: definition);

        if (palette.Count == 0) {
            return string.Empty;
        }

        var at = ((creation is null) ? -1 : palette.IndexOf(item: creation));

        return palette[(at < 0) ? ((steps > 0) ? 0 : (palette.Count - 1)) : (int)(((long)at + steps).FloorModulo(modulus: palette.Count))];
    }
    // An aim's edit as the body's own: the row derived now, from the aim its seat sent this tick, prepared with the
    // firing's other document rows under the principal that drives the body.
    private bool FireAimEdit(WorldAimEditEffect effect, in EffectFiring firing, out EffectRefusal refusal) {
        refusal = EffectRefusal.None;

        if (!firing.Preflight) {
            return Refuse(code: RuleEffectRefusal.MutationRejected, reason: "a document row is installed with its firing's commit, never delivered after it", refusal: out refusal);
        }

        var body = BodyIndexOf(source: firing.Values[WorldAimEditEffect.BodySource]);

        if (!Host.Input.TryGetBodyOwner(body: body, principal: out var principal)) {
            return Refuse(code: WorldRuleEffectRefusal.BodyInactive, reason: $"body:{body} is driven by no principal", refusal: out refusal);
        }

        var definition = Host.Definition;
        var result = SolveAim(aim: effect.Aim, body: body);

        if (result is not { } solved) {
            return Refuse(code: RuleEffectRefusal.MutationRejected, reason: $"body:{body} sends no aim the aim holds for", refusal: out refusal);
        }

        WorldMutation mutation;

        if (effect.Edit == WorldAimEdit.Place) {
            if ((PlaceAim(aim: effect.Aim, body: body) is not { Creation: { } creation } placed) || (placed.Row(id: Mint(creation: creation, definition: definition)) is not { } row)) {
                return Refuse(code: RuleEffectRefusal.MutationRejected, reason: "the aim rests nothing", refusal: out refusal);
            }
            mutation = new WorldMutation.UpsertPlacement(Placement: row, Principal: principal);
        } else {
            var target = ((effect.Target == WorldAimTarget.Aimed)
                ? ((solved is { Hit: true, Surface.Placement: { } aimedId }) ? WorldDefinitionRows.FindPlacement(id: aimedId, placements: definition.Placements) : null)
                : NamedPlacement(aim: effect.Aim, body: body, definition: definition, member: static rest => rest.Current));

            if (target is null) {
                return Refuse(code: RuleEffectRefusal.MutationRejected, reason: $"the aim names no {((effect.Target == WorldAimTarget.Aimed) ? "placement it meets" : "current placement")}", refusal: out refusal);
            }
            if (effect.Edit == WorldAimEdit.Remove) {
                if (Host.TryFindPossessedInhabitant(bodyIndex: out var possessedBody, holder: out var possessor, placementId: target.Id)) {
                    return Refuse(code: WorldRuleEffectRefusal.CarrierPossessed, reason: $"placement '{target.Id}' carries inhabitant body:{possessedBody}, possessed by {possessor.Describe()}", refusal: out refusal);
                }
                mutation = new WorldMutation.RemovePlacement(Id: target.Id, Principal: principal);
            } else {
                var values = firing.Values;

                if (!TryMoved(definition: definition, effect: effect, moved: out var moved, placement: target, values: in values)) {
                    return Refuse(code: WorldRuleEffectRefusal.BodyStateFaulted, reason: "a moved member names no number", refusal: out refusal);
                }
                mutation = new WorldMutation.UpsertPlacement(Placement: moved, Principal: principal);
            }
        }

        // The transaction composes the complete sequence once while the firing can still rewind.
        m_documentArms.Add(item: mutation);
        return true;
    }
    // A placement moved, turned or scaled by an aim's move: each authored member in place of the row's own, a position
    // written back through the row's own frame.
    private bool TryMoved(WorldAimEditEffect effect, WorldPlacement placement, WorldDefinition definition, in EffectValues values, out WorldPlacement moved) {
        moved = placement;

        Span<FixedQ4816> members = stackalloc FixedQ4816[effect.MemberSources.Count];
        Span<bool> authored = stackalloc bool[effect.MemberSources.Count];

        for (var index = 0; (index < effect.MemberSources.Count); index++) {
            var position = effect.MemberSources[index];

            if (position < 0) { continue; }
            if (!values[position].TryFinite(raw: out var raw)) { return false; }
            members[index] = FixedQ4816.FromRawBits(value: raw);
            authored[index] = true;
        }

        var frame = WorldDefinitionRows.ResolvedFrame(definition: definition, placement: placement).FixedPosition;
        var position3 = new FixedVector3(X: (authored[0] ? members[0] : frame.X), Y: (authored[1] ? members[1] : frame.Y), Z: (authored[2] ? members[2] : frame.Z));

        if (authored[4] && (members[4] <= FixedQ4816.Zero)) {
            return false;
        }

        var turned = (placement with {
            Scale = (authored[4] ? WorldAimResult.Written(value: members[4]) : placement.Scale),
            YawDegrees = (authored[3] ? WorldAimResult.Written(value: (members[3] % FixedQ4816.FromInteger(value: 360))) : placement.YawDegrees),
        });

        moved = ((authored[0] || authored[1] || authored[2])
            ? WorldPlacementFrameCompilation.WithWorldPosition(definition, turned,
                new System.Numerics.Vector3(x: WorldAimResult.Written(value: position3.X), y: WorldAimResult.Written(value: position3.Y), z: WorldAimResult.Written(value: position3.Z)))
            : turned);
        return true;
    }
}
