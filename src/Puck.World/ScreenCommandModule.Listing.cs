using System.Globalization;
using System.Text;
using Puck.Commands;
using Puck.Abstractions.Machines;

namespace Puck.World;

/// <summary>The declared screens' listing (<c>world.screens</c>) and the views' refresh cadence
/// (<c>world.view-refresh</c>). Both read only the screen binder and the live definition, which every boot shape
/// composes, so an offscreen or headless boot answers them exactly as a windowed one does.</summary>
internal sealed partial class ScreenCommandModule {
    private static readonly CommandForms WorldViewRefreshForms = CommandForms.Of(verb: "world.view-refresh", ViewRefreshForm);
    // The source-kind keyword for a screen's declared source — the stable token a piped proof asserts against. A
    // producer source reads as its producer id.
    private static string ScreenSourceKind(WorldScreenSource source) {
        return source switch {
            WorldScreenSource.Machine machine => $"machine:{machine.Instance}:{machine.Output}",
            WorldScreenSource.Producer producer => producer.Id,
            WorldScreenSource.View => "view",
            WorldScreenSource.Probe probe => $"probe:{probe.Id}",
            WorldScreenSource.Session session => $"session:{session.Destination}",
            WorldScreenSource.Text text => $"text:{text.Lines.Count}-line",
            _ => "none",
        };
    }
    // The players engaged on a screen as screen.state and world.screens print them: `p1@controls+p2(mirror)@controls-2`,
    // the port present only for a route naming ports; null when nobody is engaged.
    private static string? DescribeEngaged(IReadOnlyList<(int Display, bool Capture, string? Port)> players) => ((players.Count > 0)
        ? string.Join(
            separator: "+",
            values: players.Select(selector: static entry => $"p{entry.Display}{(entry.Capture ? string.Empty : "(mirror)")}{((entry.Port is { } port) ? $"@{port}" : string.Empty)}")
        )
        : null
    );
    // A pad screen.state prints: `<buttons>/stick(<x>, <y>)`, or `off` when no application reaches it.
    private static string DescribePad(MachinePadState? pad) => ((pad is { } image)
        ? FormattableString.Invariant(formattable: $"{((image.Buttons == MachineButtons.None)
            ? "none"
            : image.Buttons.ToString().Replace(
                comparisonType: StringComparison.Ordinal,
                newValue: "+",
                oldValue: ", "
            ))}/stick({image.LeftStick.X:0.###}, {image.LeftStick.Y:0.###})")
        : "off"
    );
    // The world.nesting listing: every level of nested worlds, as the binder last reconciled them.
    private CommandResult NestingHandler(CommandContext context, WireArgs args) => ((args.Count != 0)
        ? CommandResult.Error(output: "[world.nesting: no arguments — lists every level of nested worlds]")
        : new CommandResult(Output: $"[world.nesting: {m_binder.DescribeNesting()}]"));
    // The world.screens listing: one segment per declared screen — index, source kind, live bound/unbound state (a
    // nonzero provider handle this frame), engage policy, and the destination a pointer hit on it goes to. A query (not AcknowledgementOnly): its listing always surfaces, so a
    // piped proof can assert the test-pattern screen is bound and the None screen stays unbound (dark glass).
    private CommandResult ScreensHandler(CommandContext context, WireArgs args) {
        if (args.Count != 0) {
            return CommandResult.Error(output: "[world.screens: no arguments — lists every declared screen]");
        }

        // The LIVE definition's rows (never the boot snapshot), so a screen mutation's new source narrates honestly, then
        // each creation face showing a source, as the presentation last derived it.
        var declaredScreens = new List<WorldScreen>(collection: m_server.ReadView(context).Definition.Screens);

        foreach (var face in m_binder.Mappings.Screens) {
            if (
                (face.Index >= WorldPlacementPolicy.DerivedFaceBase(m_server.ReadView(context).Definition)) &&
                (face.Source is not WorldScreenSource.None)
            ) {
                declaredScreens.Add(item: face);
            }
        }

        if (declaredScreens.Count == 0) {
            return new CommandResult(Output: "[world.screens: none declared]");
        }

        var builder = new StringBuilder(value: "[world.screens:");

        for (var index = 0; (index < declaredScreens.Count); index++) {
            var screen = declaredScreens[index];
            var bound = (m_binder.CurrentHandle(index: screen.Index) != 0);
            // The engaged marker (only when players are engaged) — reflects the route state, kept bracket-agnostic so the
            // proof regexes are undisturbed.
            var engagedText = ((DescribeEngaged(players: m_engagement.PlayersOn(screenIndex: screen.Index)) is { } engaged)
                ? $" engaged:{engaged}"
                : ""
            );
            // How a camera or capture image crosses devices: the shared fence, or the producer's CPU wait and why.
            var orderText = ((m_binder.FenceOrderAt(index: screen.Index) is { } order)
                ? $" order:{order}"
                : ""
            );
            // A session screen's frame door: the last verdict on the shared residency it draws, the proof it was judged
            // under and each drawable frame's stamp.
            var doorText = ((m_binder.DescribeFrameDoor(index: screen.Index) is { } door)
                ? $" {door}"
                : ""
            );
            // Why a session screen does not show its destination: the authority's refusal, the one the host narrates.
            var whyText = ((m_binder.SessionWhy(index: screen.Index) is { } why)
                ? $" why:({why})"
                : ""
            );
            // The matte an engaged seat's framed view of an engageable screen shows around its picture.
            var displayText = (screen.Route.Engageable
                ? $" display:fill={(screen.Route.Display?.Fill ?? WorldScreenDisplay.DefaultFill)}"
                : ""
            );
            // The screen material a display draws through; a plain screen names none.
            var materialText = ((screen.Material is { } material)
                ? $" material:{material}"
                : ""
            );
            // How a local pad's sticks drive the pointer over the framed window.
            var padText = ((screen.Route.PadPointer is { } pad)
                ? string.Create(
                    provider: CultureInfo.InvariantCulture,
                    handler: $" padPointer:speed={pad.Speed:0.###},curve={pad.Curve:0.###},boost={pad.Boost:0.###},ramp={pad.RampSeconds:0.###}s,scroll={pad.ScrollSpeed:0.###}"
                )
                : ""
            );

            _ = builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $"{((index == 0)
                ? " "
                : " | ")}{screen.Index} {ScreenSourceKind(source: screen.Source)} {(bound
                ? "bound"
                : "unbound")} {(screen.Route.Engageable
                ? "engageable"
                : "fixed")} input:{(screen.Route.Input ?? SourceDestination.Presentation)}{materialText}{displayText}{padText}{engagedText}{orderText}{doorText}{whyText} mapping {(m_binder.Mappings.Describe(screen: screen.Index) ?? "none (no slot)")}"
            );
        }

        return new CommandResult(Output: builder.Append(value: ']').ToString());
    }
    // The views' refresh cadence: no argument echoes the divisor and the camera views registered, an integer from 1
    // through 8 sets it.
    private CommandResult ViewRefreshHandler(CommandContext context, WireArgs args) {
        if (args.Count == 0) {
            return new CommandResult(Output: $"[world.view-refresh: every {m_binder.ViewRefreshDivisor} produced frame(s); {m_binder.ActiveCameraViewCount} camera view(s) registered]");
        }

        if (
            !args.TryInt(
            index: 0,
            value: out var divisor
        ) ||
            (divisor < 1) ||
            (divisor > 8)
        ) {
            return WorldViewRefreshForms.Refuse(got: args[0].ToString());
        }

        m_binder.SetViewRefreshDivisor(divisor: divisor);

        return new CommandResult(Output: $"[world.view-refresh: every {divisor} produced frame(s)]");
    }
}
