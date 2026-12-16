using Puck.Cli.Automation;
using Puck.World.Server;

namespace Puck.Cli.Azure;

public static partial class AzureCommand {
    // Every delayed guest effect holds the machine's release lock across its guard and the effect.
    private static readonly string WorldReleaseGuestLock = $"exec 9>{WorldHostLayout.ReleaseLock} || exit $?\nflock -w 600 9 || exit $?\n";

    // The guard runs as the installed CLI's guest verb (`puck silo guard`), which reads the group record through the
    // machine's own store; every guest script defines puck_silo (WorldGuestOutputAsync).
    private static string WorldReleaseGuestGuard(WorldReleaseGuestGuardRequest request) =>
        $"puck_silo guard '{WorldHostGuest.Encode(request: request)}' || exit $?";
}