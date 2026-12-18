using System.Globalization;
using Puck.Abstractions.Presentation;
using Puck.Commands;
using Puck.Launcher;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// The host-section READ-BACK — <c>world.host</c>, the two-way read (DOCUMENT row, RESOLVED boot values). This
/// module WRITES nothing: the section is authored through
/// <c>world.row.set host &lt;json&gt;</c> — a single always-resolving row, so there is no separate insert path
/// either. A SEPARATE module from <see cref="WorldMutationCommandModule"/> because the
/// <c>world.host</c> read needs <see cref="PresentPacingControl"/> (the live target-rate lever), which would push
/// that class past its analyzer ceiling.
/// </summary>
/// <remarks>The host section is DOCUMENT-DEFAULTS class: <c>world.row.set host</c> moves the DOCUMENT (next boot for
/// the boot-only fields; the value the next boot wakes on for the target-rate live-lever field), never the live
/// lever — <c>world.target</c> owns that. <c>world.host</c>'s columns make the split visible: which fields the CLI
/// overrode (DOCUMENT vs RESOLVED) and how the target-rate lever has drifted (DOCUMENT vs LIVE).</remarks>
internal sealed class WorldHostCommandModule(WorldServer server, WorldHostSettings hostSettings, PresentPacingControl pacing) : ICommandModule {
    private static string Bool(bool value) => (value
        ? "true"
        : "false"
    );
    // The three-way read-back: DOCUMENT (the coalesced authored row), RESOLVED (the boot values after CLI override), and
    // LIVE (the target-rate session lever). One line, pipe-separated, so it stays greppable over stdout.
    private string DescribeHost(CommandContext context) {
        var document = server.ReadView(context).Definition.Host;
        var targetRate = ((pacing.TargetHertz > 0.0)
            ? pacing.TargetHertz.ToString(provider: CultureInfo.InvariantCulture)
            : "display"
        );

        return ((((((((string)$"[world.host: document {{{{{DescribeRow(host: document)}}}}} resolved {{{{presentation={PresentationToken(presentation: hostSettings.Presentation)} backend={WorldBackendTokens.Token(backend: (hostSettings.HostsOnDirectX
            ? WorldBackendPreference.DirectX
            : WorldBackendPreference.Vulkan))} ") +
            $"width={hostSettings.Width} height={hostSettings.Height} maximized={Bool(value: hostSettings.StartMaximized)} surfaceFormat={WorldHostTokens.SurfaceFormatToken(format: hostSettings.SurfaceFormat)} ") +
            $"fullscreen={Bool(value: hostSettings.Fullscreen)} presentMode={PresentModeToken(mode: hostSettings.PresentMode)} ") +
            $"targetHertz={HertzToken(hertz: hostSettings.TargetHertz)} exitAfterSeconds={hostSettings.ExitAfterSeconds} ") +
            $"colorSpace={hostSettings.ColorSpace} paperWhiteNits={HertzToken(hertz: hostSettings.PaperWhiteNits)} ") +
            $"genlock={Genlock(value: hostSettings.Genlock)}}} ") +
            $"live {{targetHertz={targetRate}}}]");
    }
    private static string DescribeRow(WorldHostDefaults host) =>
        (((((string)$"presentation={PresentationToken(presentation: host.Presentation)} backend={((host.BackendRow is not null)
            ? $"<row:{host.BackendRow}>"
            : WorldBackendTokens.Token(backend: (host.Backend ?? WorldBackendPreference.Auto)))} width={host.Width} height={host.Height} surfaceFormat={WorldHostTokens.SurfaceFormatToken(format: host.SurfaceFormat)} fullscreen={Bool(value: host.Fullscreen)} ") +
        $"presentMode={PresentModeToken(mode: host.PresentMode)} targetHertz={HertzToken(hertz: host.TargetHertz)} ") +
        $"exitAfterSeconds={host.ExitAfterSeconds} genlock={Genlock(value: host.Genlock)} listen={Endpoint(value: host.Listen)} authority={Endpoint(value: host.Authority)} ") +
        $"colorSpace={host.ColorSpace} paperWhiteNits={((host.PaperWhiteNits is { } paperWhite) ? HertzToken(hertz: paperWhite) : "(sdr white)")}");
    private static string Endpoint(string? value) => (value ?? "(local)");
    private static string Genlock(string? value) => (value ?? "(none)");
    private static string HertzToken(double hertz) => hertz.ToString(provider: CultureInfo.InvariantCulture);
    private static string PresentModeToken(PresentMode mode) => mode.ToString().ToLowerInvariant();
    private static string PresentationToken(WorldHostPresentation presentation) => presentation.ToString().ToLowerInvariant();

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.host",
            description: "Reads the host section three ways (Immediate): the DOCUMENT row (the authored host defaults, absence coalesced to the built-in default), the RESOLVED boot values (the document overlaid by the CLI window/backend flags), and the LIVE lever value (world.target's present Hz) — so an author sees which fields the CLI overrode and how the target-rate lever has drifted.",
            handler: (context, args) => ((CommandResult.RequireNoArguments(
                args: args,
                verb: "world.host"
            ) is { } refusal)
            ? refusal
            : new CommandResult(Output: DescribeHost(context)))
        );
    }
}
