using System.Text.Json.Nodes;
using Puck.Abstractions.Machines;

namespace Puck.World;

public static partial class WorldDefinitionFileSource {
    // The own layer is the compact root with just its imports removed. An edit to a few ordinary
    // members can keep the other members' bytes and the detached module walk. Prove each changed
    // member still contributes the same declarations and ordered references. A different footprint,
    // root shape or set of import entries goes through the complete walk and its site diagnostics.
    private static ComposedLayer? EditOwnLayer(ComposedLayers held, byte[] bytes, string? key,
        string? previousKey, IMachineValidationCatalog? catalog) {
        var own = held.Own;
        if (!held.HasImports || own.Walk is null || previousKey != own.Key ||
            own.Members.Any(static member => !WorldDefinitionMembers.IsModelMember(member.Name)) ||
            MembersOf(held.OwnBytes) is not { } before || MembersOf(bytes) is not { } after ||
            before.Length != after.Length || after.Length != own.Members.Length + 1) { return null; }

        var changes = new List<(Member Old, Member New)>();
        long visited = 0;
        for (var index = 0; index < after.Length; index++) {
            var left = before[index];
            var right = after[index];
            if (left.Name != right.Name) { return null; }
            if (held.OwnBytes.AsSpan(left.Start, left.Length).SequenceEqual(bytes.AsSpan(right.Start, right.Length))) { continue; }
            if (right.Name == WorldDocumentBasis.ImportsMemberName || !WorldDefinitionMembers.IsModelMember(right.Name)) { return null; }
            visited += left.Length + (long)right.Length;
            if (visited > bytes.Length) { return null; }
            changes.Add((left, right));
        }

        var values = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (left, right) in changes) {
            var oldPart = new JsonObject { [left.Name] = JsonNode.Parse(held.OwnBytes.AsSpan(left.Start, left.Length)) };
            var part = new JsonObject { [right.Name] = JsonNode.Parse(bytes.AsSpan(right.Start, right.Length)) };
            var oldWalk = WorldModuleExports.Walk(oldPart, own.Description, catalog);
            var walk = WorldModuleExports.Walk(part, own.Description, catalog);
            if (!oldWalk.Declared.SetEquals(walk.Declared) ||
                !oldWalk.Detached().References.SequenceEqual(walk.Detached().References)) { return null; }
            values.Add(right.Name, Compact(part[right.Name]));
        }

        var json = ReplaceValues(own.Json, own.Members, values, out var members);
        WorldBootWork.Count(WorldBootWork.CompositionWalksShared);
        return own with { Json = json, Members = members, Key = key };
    }

    // Both a shaped layer and a merged result are compact objects. Keep the unchanged key and
    // value spellings, and allocate the final output once, even for a replacement that grows.
    private static byte[] ReplaceValues(byte[] prior, Member[] order, Dictionary<string, byte[]> values, out Member[] members) {
        var size = checked(2 + Math.Max(0, order.Length - 1));
        foreach (var item in order) {
            size = checked(size + (item.Start - item.KeyStart) + (values.TryGetValue(item.Name, out var value) ? value.Length : item.Length));
        }
        var bytes = new byte[size];
        members = new Member[order.Length];
        bytes[0] = (byte)'{';
        var at = 1;
        for (var index = 0; index < order.Length; index++) {
            var item = order[index];
            if (index > 0) { bytes[at++] = (byte)','; }
            var keyStart = at;
            var key = prior.AsSpan(item.KeyStart, item.Start - item.KeyStart);
            key.CopyTo(bytes.AsSpan(at));
            at += key.Length;
            var value = values.TryGetValue(item.Name, out var edited) ? edited.AsSpan() : prior.AsSpan(item.Start, item.Length);
            value.CopyTo(bytes.AsSpan(at));
            members[index] = new Member(item.Name, keyStart, at, value.Length);
            at += value.Length;
        }
        bytes[at] = (byte)'}';
        return bytes;
    }
}
