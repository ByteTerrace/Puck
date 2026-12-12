using Puck.Commands;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.World.Client;

namespace Puck.World;

/// <summary>The editor's presentation-only inspector and observational timestamp toggles.</summary>
internal sealed partial class WorldInspectionCommandModule(WorldEditorSeats seats, WorldGpuTiming timing, WorldRenderProbe? probe = null, WorldInspector? inspector = null, WorldCursorFeed? cursor = null, IGpuWorkRegistry? gpu = null) : ICommandModule {
    private static readonly CommandForms WorldInspectForms = CommandForms.Of(verb: "world.inspect", "on|off|toggle");
    private static readonly CommandForms WorldGpuTimingForms = CommandForms.Of(verb: "world.gpu-timing", "on|off|timeline|summary", "[on|off|summary] all");
    private CommandResult Inspect(CommandContext context, WireArgs args) {
        if (inspector is null) { return CommandResult.Error(output: "[world.inspect: requires GPU presentation]"); }
        if (args.Count != 0) {
            if ((args.Count != 1) || (!args.Is(index: 0, value: "on") && !args.Is(index: 0, value: "off") && !args.Is(index: 0, value: "toggle"))) {
                return WorldInspectForms.Refuse();
            }
            seats.SetInspector(slot: context.Slot, enabled: (args.Is(index: 0, value: "toggle")
                ? !seats.InspectorEnabled(slot: context.Slot)
                : args.Is(index: 0, value: "on")
            ));
        }
        return new CommandResult(Output: inspector.Describe(slot: context.Slot));
    }
    private CommandResult Timing(CommandContext context, WireArgs args) {
        if (!timing.Available) { return CommandResult.Error(output: "[world.gpu-timing: requires a composed GPU render graph]"); }
        // A trailing `all` lists every node and pass, idle ones included, in the readout the other word selects.
        var all = ((args.Count > 0) && args.Is(index: (args.Count - 1), value: IdleFold.AllWord));
        var words = (all ? (args.Count - 1) : args.Count);

        if (words > 1) { return WorldGpuTimingForms.Refuse(); }
        if (words == 1) {
            if (args.Is(index: 0, value: "timeline")) { return (all ? WorldGpuTimingForms.Refuse() : new CommandResult(Output: timing.DescribeTimeline())); }
            if (args.Is(index: 0, value: "summary")) { return new CommandResult(Output: timing.DescribeSummary(all: all)); }
            if (!args.Is(index: 0, value: "on") && !args.Is(index: 0, value: "off")) {
                return WorldGpuTimingForms.Refuse();
            }
            timing.Set(enabled: args.Is(index: 0, value: "on"));
        }
        return new CommandResult(Output: timing.Describe(all: all));
    }

    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(name: "world.cost", audience: CommandAudience.Host, description: $"Reads live placement cost: {WorldCostForms.Spelling}. Prints exclusive words and separate shared program overhead. world.cost sky reads the sky, composite and environment passes and their layer rows from each node's latest completed submission.", forms: WorldCostForms,
            handler: Cost, routing: CommandRouting.Immediate, bindability: CommandBindability.Bindable);
        yield return CommandDefinition.WithWireArgs(name: "world.inspect", audience: CommandAudience.Host, description: $"Shows the acting seat's pointer, camera, counts and reload diagnostics: {WorldInspectForms.Spelling}; bare prints the same text as its panel.", forms: WorldInspectForms,
            handler: Inspect, routing: CommandRouting.Immediate, bindability: CommandBindability.Bindable);
        yield return CommandDefinition.WithWireArgs(name: "world.explain", description: "Requests the acting seat or pane's pointer pixel once through its shared GPU picker and, after its fence, reports the pixel's material. A missing pixel names its refusal; no simulation state changes.",
            handler: Explain, routing: CommandRouting.Immediate, bindability: CommandBindability.Unbindable, audience: CommandAudience.Host);
        yield return CommandDefinition.WithWireArgs(name: "world.gpu-timing", description: $"Enables observational per-pass timestamps. {WorldGpuTimingForms.Spelling}. Bare reports milliseconds per submission (per-submission, averaged over samples where the pass ran) and per presented frame (per-presented-frame, averaged across every frame in the window with skipped frames counting as zero) over each node's completed submission window and marks stale rows, each row ending with the pass's longest submission (max-submission) and the frame it rendered in (maxFrame). The queue's work outside the passes follows over the same window: upload/<residency> (each residency's frame upload per presented frame and per upload, with its copies, still, pose and shadows parts), background/<kind> (each kind of background job) and the split of the interval between consecutive frame ends. The parts are passes, upload, background, unmarked commands within submissions and idle-upper-bound (the remaining gaps between timed submissions, which may also contain presentation or a wait). Only consecutive frame pairs contribute. The longest interval also lists its host and submit gaps, passes, uploads and jobs. While the readout is on it also holds the longest host interval since it turned on (one past one and a half times the recent mean), read once that frame's timestamps complete, and prints it last as held-spike: the window then, with that frame in the longest frame's place, so a rare long frame is attributed however long ago it happened; turning the readout on again forgets it. Timeline prints each node's latest timed submission (per-submission) as a span on the queue's clock among the uploads and background jobs that ran with them, each with the gap before it. Summary prints each node's passes summed per presented frame (per-presented-frame), largest first, with a total, then the upload, background and queue lines. Bare and summary fold what measured nothing into one closing line, `idle: <reason> <n> <family>s, …; <reason> … (… use 'all' to list)`: a pass that is `stale` or `unmeasured`, a pass whose timings are all `zero`, a node `awaiting` completed timestamps or `refused` timing, each counted under the leading letters of its node's name (`source`, `session`, `view`); `all` after any of on, off or summary lists every node and pass as the full readout. Each readout opens with the World's settled stamp, the adapter's graphics clock over the window it covers (median, range, its share of the adapter's highest clock, utilization) and the world view's render scale, because a driver that lowers the clock under vsync makes the milliseconds read high; without an adapter provider it says so. Next comes a `presentation:` line naming how presentation was paced over the window (unbounded, paced, or changed-within-window; world.unbounded), and, when the window held an idle gap of a millisecond or more (idle-upper-bound) while not unbounded, one `!!` line saying its means mix two GPU states, since the frames after an idle gap cost more. Each pass also prints its median beside its mean (median-submission; a node's median per presented frame in summary; queue-median under the queue line), so a window that held two states reads a mean far from its median. Dynamic resolution and the background allowance can keep recording when the readout is off.", forms: WorldGpuTimingForms,
            handler: Timing, routing: CommandRouting.Immediate, bindability: CommandBindability.Bindable, audience: CommandAudience.Host);
    }
}
