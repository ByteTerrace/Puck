using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldDocument {
    // A body's identity claims one of the world's exported avatars, or none. The install it derives is the world's own
    // program (Principal.World) and untaped, so a drive re-applying this command derives it again; the claim is set on
    // the seated identity, which the body's avatar-guarded selectors read, and saved with the character it belongs to.
    private void ApplyAvatarClaim(WorldCommand.ClaimAvatar claim, int connectionId, long correlationId) {
        string? key = null;

        if (claim.Avatar is { } name) {
            if (!WorldAvatarModule.TryExport(definition: Host.Definition, module: out var module, name: name, reason: out var reason)) {
                EchoAvatar(connectionId: connectionId, correlationId: correlationId, message: $"body:{claim.EntityIndex} avatar '{name}' refused: {reason}", rejected: true);

                return;
            }

            // The table every authority on this host resolves claims against, so the module crosses with the body.
            key = Host.AvatarModules.Add(module: module!);
            InstallAvatar(module: module!);
        }
        if (Host.Population.SetAvatarClaim(bodyIndex: claim.EntityIndex, key: key) is not { } identity) {
            EchoAvatar(connectionId: connectionId, correlationId: correlationId, message: $"body:{claim.EntityIndex} seats no identity to claim an avatar", rejected: true);

            return;
        }
        // A character this host's account owns keeps its claim; a visitor's travels in its projection instead.
        _ = Host.Account.TrySave(identity: identity, reason: out _);
        EchoAvatar(connectionId: connectionId, correlationId: correlationId, message: $"body:{claim.EntityIndex} avatar={(claim.Avatar ?? "none")} claim={(key ?? "none")}", rejected: false);
    }
    /// <summary>Queues the install of an avatar module this authority resolved itself, as the world's own program, for the
    /// next drain (<see cref="WorldAvatarInstall"/>). Untaped: the command or arrival that derived it is on the tape, and
    /// a drive derives it again; a second install of one module adds nothing.</summary>
    /// <param name="module">The module.</param>
    internal void InstallAvatar(WorldDefinition module) => EnqueueMutation(mutation: new WorldMutation.InstallAvatar(Module: module, Principal: Principal.World));
    /// <summary>Queues, through the taped door, the install of each module the identities seated on newly landed bodies
    /// claim and this world has not decided: the arrival's half of the claim. Taped, because the module is resolved from
    /// the host's table, which a drive of this world alone does not hold; a re-landing installs nothing, since the tape
    /// carries the install. A claim the table cannot resolve installs nothing, and the body wears the world's own avatar.</summary>
    /// <param name="slots">The landed bodies' indices.</param>
    /// <returns>How many installs were queued.</returns>
    internal int InstallClaimedAvatars(IReadOnlyList<int> slots) {
        var queued = 0;
        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var slot in slots) {
            if ((Host.Population.EntryBody(index: slot)?.Profile?.Avatar is not { } key) || !seen.Add(item: key) ||
                WorldAvatarInstall.IsInstalled(definition: Definition, key: key) ||
                !Host.AvatarModules.TryResolve(key: key, module: out var module)) {
                continue;
            }

            EnqueueTapedMutation(actor: Principal.World, mutation: new WorldMutation.InstallAvatar(Module: module!, Principal: Principal.World));
            queued++;
        }
        return queued;
    }
    private void EchoAvatar(int connectionId, long correlationId, string message, bool rejected) {
        if (Host.Output.HasNarrationSink) {
            Host.Output.Narrate(channel: (rejected ? "identity.avatar refused" : "identity.avatar"), text: $"[identity.avatar{(rejected ? " refused" : string.Empty)}: {message}]");
        }
        Host.EchoTap?.Invoke(obj: new WorldEditEcho(
            Message: message,
            Rejected: rejected,
            Kind: WorldEditEchoKind.Avatar,
            ConnectionId: connectionId,
            CorrelationId: correlationId
        ));
    }
}
