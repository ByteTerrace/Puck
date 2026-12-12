using Puck.Commands;
using Puck.Launcher;

namespace Puck.World;

/// <summary>
/// The operator's levers over presentation pacing, both held by the window pump's <see cref="PresentPacingControl"/>:
/// <c>world.lockstep</c> (<see cref="PresentPacingControl.TickLocked"/>), which makes a windowed World present the way the
/// offscreen host does, one step a frame at most and each frame's presentation interval the simulation time it advanced, so
/// stills of the same ticks render the same images on every run; and <c>world.unbounded</c>
/// (<see cref="PresentPacingControl.Unbounded"/>), which on a window booted able to present unbounded removes the present
/// timer and the refresh wait, so the GPU queue never idles between frames and a reading of the frame's work sees one state of
/// the GPU.
/// </summary>
/// <param name="pacing">The window pump's pacing control.</param>
public sealed class WorldPresentPacingCommandModule(PresentPacingControl pacing) : ICommandModule {
    private static readonly CommandForms WorldLockstepForms = CommandForms.Of(verb: "world.lockstep", "[on|off]");
    private static readonly CommandForms WorldUnboundedForms = CommandForms.Of(verb: "world.unbounded", "[on|off]");

    private CommandResult DescribeLockstep() => new(Output: (pacing.TickLocked
        ? $"[world.lockstep: on — at most one tick a frame, and presentation advances exactly the ticks stepped; lighting={(pacing.ConvergesLighting ? "converged" : "budgeted")}]"
        : "[world.lockstep: off — presentation runs on the display's clock and interpolates between ticks]"));
    private CommandResult DescribeUnbounded() => new(Output: (pacing.Unbounded
        ? $"[world.unbounded: on — frames present with no timer and no refresh wait{(pacing.TickLocked ? "; lockstep is on, so frames are paced by ticks until it is off" : string.Empty)}]"
        : $"[world.unbounded: off — frames are paced by the present timer and the display's clock, and the GPU queue can idle between them{(pacing.UnboundedCapable ? string.Empty : "; this window was not booted able to present unbounded")}]"));

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Host,
            bindability: CommandBindability.Unbindable,
            name: "world.lockstep",
            description: $"Reads or sets lockstep presentation (Immediate, the operator's): {WorldLockstepForms.Spelling}. On, the windowed host steps the simulation at most once a presented frame, and every frame presents the completed tick itself rather than interpolating toward it, as a frame held for a settled capture does, and advances presentation animation (gait and foot plants, effectors, followers) by exactly the ticks completed since the last frame it captured, so a frame the render graph skips drops no time; hosted machines finish each tick through their synchronous advance before screen video is read; by default the renderer finishes tracing the irradiance volume's window before each frame instead of taking what an asynchronous trace has landed (startup --budgeted-lighting retains normal budgeted lighting independently of this clock pin), and adapts exposure over the frame's own presentation time; and an ordinary settled still converges over one fresh temporal jitter period rather than observing the history the display's frames built. With lighting convergence enabled, captures of the same ticks of the same script in fresh Worlds then render the same images, byte for byte but for a 1-level residue on a few pixels, however fast the display runs or how loaded the machine is. A display slower than the simulation rate slows the simulation rather than skipping ticks; the simulation's state never depends on the lever. Off (the default), presentation runs on the display's wall clock and interpolates between ticks. Use it for repeatable debug stills (see world.at).",
            forms: WorldLockstepForms,
            handler: (_, args) => {
                if (args.Count == 0) {
                    return DescribeLockstep();
                }

                if ((args.Count != 1) || !(args.Is(index: 0, value: "on") || args.Is(index: 0, value: "off"))) {
                    return WorldLockstepForms.Refuse();
                }

                pacing.SetTickLocked(locked: args.Is(index: 0, value: "on"));

                return DescribeLockstep();
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Host,
            bindability: CommandBindability.Unbindable,
            name: "world.unbounded",
            description: $"Reads or sets unbounded presentation (Immediate, the operator's): {WorldUnboundedForms.Spelling}. On, the window presents with no present timer and no refresh wait, so the GPU queue stays backlogged and a pass reads the same however long it is watched; off, frames are paced by the timer and the display, and after any idle gap of a millisecond or more the passes cost more for several frames, so a mean over a window mixes two GPU states. Take a pass or tree timing standing still with it on; world.gpu-timing and world.fps name the mode of the window they report. Only a window booted with --unbounded-presentation (puck_world_start's unbounded, with windowed) can; any other refuses and says how to boot one. A benchmark play decides the mode itself, so this refuses while one plays. Lockstep presentation (world.lockstep) paces frames by ticks whatever this reads. Presentation only: the simulation never depends on it.",
            forms: WorldUnboundedForms,
            handler: (_, args) => {
                if (args.Count == 0) {
                    return DescribeUnbounded();
                }

                if ((args.Count != 1) || !(args.Is(index: 0, value: "on") || args.Is(index: 0, value: "off"))) {
                    return WorldUnboundedForms.Refuse();
                }

                return ((pacing.SetUnbounded(unbounded: args.Is(index: 0, value: "on")) is { } refusal)
                    ? CommandResult.Error(output: $"[world.unbounded: refused: {refusal}]")
                    : DescribeUnbounded());
            }
        );
    }
}
