using System.Globalization;
using Puck.Commands;
using Puck.SignedDistance;
using Puck.World.Client;
using Puck.World.Protocol;

namespace Puck.World;

public sealed partial class WorldRenderLeverCommandModule {
    private static readonly CommandForms WorldToleranceForms = CommandForms.Of(verb: "world.tolerance", "[<form|edges|light|value|lag> <amount>]", "scale <share>", "reference [on|off]", "world");
    private CommandDefinition ToleranceCommand() => CommandDefinition.WithWireArgs(
        audience: CommandAudience.Anyone,
        bindability: CommandBindability.Bindable, name: "world.tolerance",
        description: "How far the views may stand from their reference, live: " + WorldToleranceForms.Spelling + ". form and edges are the display pixels a surface and a shading edge may sit from their place, light the display pixels a smooth light term is shared across, value the levels of 255 a pixel's light may read from the reference's (it decides the taps a sampled light term reads, the least reflection that traces a ray and the change that shades a held pixel again), lag the frames a standing pixel's shading may wait. scale runs every member that many times as coarse, the share a device takes of a look's tolerances. reference renders every view with no tolerance at all, the picture a capture is measured against. world hands the members back to the world's own render.tolerance. No argument echoes the members, the scale, and what each decides.",
        forms: WorldToleranceForms,
        handler: (context, args) => {
            var render = server.ReadView(context).Render;

            CommandResult Echo() => ToleranceEcho(render: render);
            if (args.Count == 0) { return Echo(); }
            WorldSessionLever lever;

            if ((args.Count == 1) && args.Is(index: 0, value: "world")) {
                lever = WorldSessionLevers.TolerancePolicy(tolerance: null);
            } else if (args.Is(index: 0, value: "reference") && (args.Count is 1 or 2)) {
                var on = ((args.Count == 1) ? !settings.Reference : ParseOnOff(token: args[1]));

                if (on is not { } reference) { return WorldToleranceForms.Refuse(args: in args, got: args[1].ToString()); }
                lever = WorldSessionLevers.ToleranceScalePolicy(scale: settings.ToleranceScale, reference: reference);
            } else if ((args.Count == 2) && CommandArgs.TryParseFloat(text: args[1], value: out var value)) {
                if (args.Is(index: 0, value: "scale")) {
                    if (SdfTolerance.ScaleRefusal(scale: value, path: "scale") is not null) { return WorldToleranceForms.Refuse(args: in args, got: args[1].ToString()); }
                    lever = WorldSessionLevers.ToleranceScalePolicy(scale: value, reference: settings.Reference);
                } else {
                    var held = (settings.Tolerance ?? render.Tolerance ?? SdfTolerance.Bound);
                    var changed = (args.Is(index: 0, value: "form") ? (held with { Form = value })
                        : args.Is(index: 0, value: "edges") ? (held with { Edges = value })
                        : args.Is(index: 0, value: "light") ? (held with { Light = value })
                        : args.Is(index: 0, value: "value") ? (held with { Value = value })
                        : args.Is(index: 0, value: "lag") ? (held with { Lag = value })
                        : ((SdfTolerance?)null));

                    if (changed is null) { return WorldToleranceForms.Refuse(args: in args, got: args[0].ToString()); }
                    if (changed.Refusal(path: "world.tolerance") is not null) { return WorldToleranceForms.Refuse(args: in args, got: args[1].ToString()); }
                    lever = WorldSessionLevers.TolerancePolicy(tolerance: changed);
                }
            } else { return WorldToleranceForms.Refuse(args: in args, got: args[0].ToString()); }
            return link.SubmitSynchronous(
                onAccepted: Echo,
                payload: new WorldSubmissionPayload.Lever(Value: lever),
                principal: context.Principal,
                verb: "world.tolerance"
            );
        });
    // The members as authored, the scale, and the members the frames run with what each decides, so a reader sees the
    // number a decision took beside the tolerance it took it from.
    private CommandResult ToleranceEcho(WorldRenderDefaults render) {
        var authored = (settings.Tolerance ?? render.Tolerance ?? SdfTolerance.Bound);
        var runs = settings.ToleranceOf(render: render);
        var source = ((settings.Tolerance is not null) ? "session" : ((render.Tolerance is not null) ? "world" : "bound"));
        var detail = (float.IsFinite(f: runs.DetailRows)
            ? ((100f * runs.DetailRows).ToString(format: "0.#", provider: CultureInfo.InvariantCulture) + "%")
            : "every-triangle");

        return new CommandResult(Output: string.Create(provider: CultureInfo.InvariantCulture, handler:
            $"[world.tolerance: form={authored.Form}px edges={authored.Edges}px light={authored.Light}px value={authored.Value}lv lag={authored.Lag}f source={source} scale={settings.ToleranceScale} reference={(settings.Reference ? "on" : "off")} | runs form={runs.Form}px edges={runs.Edges}px light={runs.Light}px value={runs.Value}lv lag={runs.Lag}f | bake-rows={(100f * runs.BakeRows):0.#}% detail-rows={detail} grid={(100f * runs.Grid):0.#}% light-cell={runs.LightCell}px light-change={(100f * runs.LightChange):0.##}% hold={runs.HoldFrames}f occlusion-rays={SdfSurfaceQuality.AoSamples(tolerance: runs)} shadow-taps={SdfSurfaceQuality.ShadowTaps(tolerance: runs)} frost-taps={SdfSurfaceQuality.GlassFrostTaps(tolerance: runs)} reflection-least={(100f * runs.ReflectionLeast):0.##}%]"));
    }
}
