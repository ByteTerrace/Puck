using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldRuleHost {
    // A state cell written as the body's own edit: the write a tool makes for its seat, submitted with the firing's other
    // document rows under the principal that drives the body, so that principal's grant over the row judges it at compose
    // and its world.undo takes it back.
    private bool FireStateEdit(WorldStateEditEffect effect, in EffectFiring firing, out EffectRefusal refusal) {
        refusal = EffectRefusal.None;

        if (!firing.Preflight) {
            return Refuse(code: RuleEffectRefusal.MutationRejected, reason: "a document row is installed with its firing's commit, never delivered after it", refusal: out refusal);
        }

        var body = BodyIndexOf(source: firing.Values[WorldStateEditEffect.BodySource]);

        if (!Host.Input.TryGetBodyOwner(body: body, principal: out var principal)) {
            return Refuse(code: WorldRuleEffectRefusal.BodyInactive, reason: $"body:{body} is driven by no principal", refusal: out refusal);
        }
        if (!firing.Values[WorldStateEditEffect.ValueSource].TryFinite(raw: out var value)) {
            return Refuse(code: WorldRuleEffectRefusal.BodyStateFaulted, reason: $"the value written to '{effect.Row}' is no number", refusal: out refusal);
        }

        m_documentArms.Add(item: new WorldMutation.UpsertStateCell(
            Key: effect.Cell,
            Kind: WorldDocumentWriteKind.Set,
            Principal: principal,
            Row: effect.Row,
            Value: ((effect.Kind == CellKind.Bool) ? ((value != 0L) ? 1L : 0L) : value)
        ));
        return true;
    }
}
