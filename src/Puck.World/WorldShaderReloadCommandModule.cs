using Puck.Commands;
using Puck.SdfVm;
using Puck.Shaders;

namespace Puck.World;

/// <summary>
/// The SDF kernel reload surface, <c>world.shaders.reload</c> and <c>world.shaders.status</c>: every presentation shape
/// that renders an SDF residency, windowed or offscreen, registers it, since reloading kernels needs a renderer and no
/// window. A reload compiles the kernel sources its tree carries with the World's toolchain into the per-user shader
/// cache the build compiles kernels into (<see cref="ShaderCompiler.DefaultCacheDirectory"/>), so the build after an
/// edit publishes what the reload compiled, and a reload of an unedited source is a hit on what the build compiled.
/// </summary>
/// <param name="renderProbe">The render probe whose residency the verbs report, and whose reload a text session holds
/// for.</param>
/// <param name="binder">The screen binder whose every residency a reload reaches, the world's own and each view's.</param>
/// <param name="compiler">The World's shader compiler, whose toolchain a carried kernel source compiles with.</param>
/// <param name="iterations">The edit-loop clock each reload begins a loop on.</param>
/// <param name="source">The world's document origin, whose checkout (when it runs from one) holds the kernel tree a reload
/// with no argument reads.</param>
internal sealed class WorldShaderReloadCommandModule(WorldRenderProbe renderProbe, WorldScreenBinder binder, ShaderCompiler compiler, WorldIterationClock iterations, WorldDefinitionSource source) : ICommandModule {
    private static readonly CommandForms WorldShadersReloadForms = CommandForms.Of(verb: "world.shaders.reload", "[tree]");

    // The kernel tree of the checkout the World's document lives in (the one the source watch reads), or null when the
    // World runs from no checkout or the checkout carries no kernel tree, as a player's install does. A composition's
    // document is staged outside the checkout, so its saved-document sidecar, which sits beside the source, names it too.
    private string? CheckoutKernelTree() {
        foreach (var path in (string?[])[source.SourcePath, source.CompositionOrigin?.SavedDocument]) {
            if ((path is not null) && (WorldBuildCurrency.CheckoutOf(path: path) is { } checkout) && Directory.Exists(path: SdfKernelSet.SourceTree(checkout: checkout))) {
                return SdfKernelSet.SourceTree(checkout: checkout);
            }
        }

        return null;
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.shaders.bake-capture",
            description: "Captures the world residency's next mesh bake batch that asks for gradients into a file, for puck mesh replay-bake to run the gradient and surface kernels again on the same inputs with any SPIR-V and compare every sample with the CPU: <path> arms it, <path> miss arms it to pass over every batch whose device samples match the CPU's in distance with no error sample (a distance of +0 with a zero gradient) and take the first that misses, lattice <selector> takes only a batch holding a lattice of that group, status reports the latest. The allowance can give the same selector different sample ranges across cold boots. Replay the capture file to use its exact inputs. Captures are never shipped. The file holds the pass block, the program's words, the dynamic transforms, the sampled table, the point table and the instance masks the kernel read, the samples the device wrote, and the CPU's answer to each lattice with gradients (the field of its group, sampled and tapped as puck mesh audit --cpu does). A capture is taken only while the bake has gradient batches to take: arm it before a cold bake (world.residency shows the bake's progress).",
            handler: (_, args) => {
                if (renderProbe.Residency is not { } residency) { return CommandResult.Error(output: "[world.shaders.bake-capture: renderer not ready]"); }
                if ((args.Count == 1) && args.Is(index: 0, value: "status")) {
                    return new CommandResult(Output: $"[world.shaders.bake-capture: armed={(residency.BakeCapture.Armed ? "yes" : "no")} skipped={residency.BakeCapture.Skipped} latest={(residency.BakeCapture.Latest ?? "none")}]");
                }
                const string Usage = "[world.shaders.bake-capture: <path> [miss] [lattice <selector>]|status]";

                if (args.Count < 1) { return CommandResult.Error(output: Usage); }

                var untilMiss = false;
                int? selector = null;

                for (var index = 1; (index < args.Count); index++) {
                    if (args.Is(index: index, value: "miss")) {
                        untilMiss = true;
                    } else if (args.Is(index: index, value: "lattice") && ((index + 1) < args.Count) && int.TryParse(s: args[index + 1].ToString(), style: System.Globalization.NumberStyles.AllowLeadingSign, provider: System.Globalization.CultureInfo.InvariantCulture, result: out var parsed)) {
                        selector = parsed;
                        index++;
                    } else {
                        return CommandResult.Error(output: Usage);
                    }
                }

                var path = Path.GetFullPath(path: args[0].ToString());

                residency.BakeCapture.Arm(note: $"document={source.SourcePath ?? "unknown"} residency={residency.Name}", path: path, selector: selector, untilMiss: untilMiss);
                return new CommandResult(Output: $"[world.shaders.bake-capture: armed path={path} until-miss={(untilMiss ? "yes" : "no")} lattice={(selector?.ToString(provider: System.Globalization.CultureInfo.InvariantCulture) ?? "any")}]");
            });
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.shaders.tier",
            description: "Selects which tier shades authored programs: [automatic|interpreted]. automatic uses each program's published kernels as they arrive and interprets pending programs; interpreted forces the interpreter. A glass pixel whose interfaces use different programs remains interpreted. Changing the tier re-renders shading; specialization continues in either mode. Answers the tier line world.shaders.status prints: the tier, the authored programs the residency shades by state (standing: shaded by a unit that serves the frame while the program's exact unit builds behind it, as after the frame's light table or debug view changed), and whether views shade in bins (bins=on only while the lever is on and a program is active). world.counters sdf.residency.shade counts the frames and programs that fell to the interpreter, those that had a unit before, and the units each proof's change moved.",
            handler: (_, args) => {
                if (renderProbe.Residency is not { } node) { return new CommandResult(Output: "[world.shaders.tier: renderer not ready]"); }
                if ((args.Count > 1) || ((args.Count == 1) && !args.Is(index: 0, value: "automatic") && !args.Is(index: 0, value: "interpreted"))) {
                    return CommandResult.Error(output: "[world.shaders.tier: automatic|interpreted]");
                }
                if (args.Count == 1) { node.InterpretShade = args.Is(index: 0, value: "interpreted"); }
                return new CommandResult(Output: TierLine(node: node));
            });
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.shaders.bins",
            description: "Selects how a frame that runs authored programs shades its views, for comparing them: [on|off]. on shades in bins: a filter pass writes each pixel's filtered occlusion and shadows and sorts the 8x8 tiles by whether any pixel has a program, then views shades the tiles with no program on the plain kernel and the rest on the shading tier world.shaders.tier selects; off shades every pixel in one unsplit dispatch on that tier. Changing it rebuilds the views' graphs; a frame with no program always shades unsplit.",
            handler: (_, args) => {
                if (renderProbe.Residency is not { } node) { return new CommandResult(Output: "[world.shaders.bins: renderer not ready]"); }
                if ((args.Count > 1) || ((args.Count == 1) && !args.Is(index: 0, value: "on") && !args.Is(index: 0, value: "off"))) {
                    return CommandResult.Error(output: "[world.shaders.bins: on|off]");
                }
                if (args.Count == 1) { node.BinShade = args.Is(index: 0, value: "on"); }
                return new CommandResult(Output: $"[world.shaders.bins: {(node.BinShade ? "on" : "off")}]");
            });
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.shaders.reload",
            description: $"Reloads SDF kernels on the next produced frame: {WorldShadersReloadForms.Spelling}. Reads the kernels the tree's passes directory carries and keeps the rest: a kernel's sdf-*.comp.hlsl source compiles to the running backend alone, through the per-user shader cache the build shares (an unchanged source is a cache hit), and a kernel carried only as bytecode loads as it stands. With no argument it reads the kernel tree of the checkout the World's document lives in (src/Puck.SdfVm/Assets/Shaders/Sdf there), so editing a kernel and reloading is one step; a World with no such checkout (a player's install) reads the deployed Assets/Shaders/Sdf, which carries the build's bytecode and the sources it compiled (an unedited build's sources are cache hits). An argument names another tree. The answer's directory= names the passes directory it read and shared= the include directory its sources resolve their shared headers through: the headers beside the tree when it has a checkout's shape (a src/Puck.Shaders/Assets/Shaders beside its src/Puck.SdfVm) or a deployment's, the running build's own otherwise. Compiles once for the current device and publishes installed batches to its scenes. A parked scene adopts the current batch on wake. Kernels install as they compile, quickest first, so a light kernel's change shows while a heavy kernel still compiles, and each installed batch prints '[shaders.reload: request=N installed pipelines=K]'. Replaces changed pipelines while retaining world state, GPU buffers and textures; a compile error (reported with its file and line), a failed load or pipeline build, or kernels that do not read this host's interface (compiled against another SDF instruction set, or binding what the host does not place there), keeps the kernels installed before it; DXIL kernels are checked through the dxcompiler beside dxc. The request completes off the frame thread and reports its outcome on stderr ('[shaders.reload: request=N applied|unchanged|failed ...]'); a text session's later lines wait for it, a session that settles its results (an operator attachment's call) answers with the outcome in world.shaders.status's form, and world.shaders.status reports it too. Binding/ABI changes require a host rebuild; child engines and overlay/postprocess shaders are outside this command.",
            forms: WorldShadersReloadForms,
            handler: (context, args) => {
                if (renderProbe.Residency is not { } node) {
                    return CommandResult.Error(output: "[world.shaders.reload: renderer not ready]");
                }
                try {
                    if (node.ShaderReloadStatus.State == "pending") {
                        return CommandResult.Error(output: "[world.shaders.reload: another request is pending — world.shaders.status]");
                    }
                    if (!binder.RequestShaderReload(compiler: compiler, tree: (args.Count == 0 ? CheckoutKernelTree() : args.Tail(start: 0)))) {
                        return CommandResult.Error(output: "[world.shaders.reload: no reload owner available]");
                    }
                    var status = node.ShaderReloadStatus;
                    var request = status.RequestId;

                    _ = iterations.Begin(name: "world.shaders.reload", named: false, shaderRequest: request);

                    // The issuing text session's later lines wait for the outcome, so a script reads what the reload did
                    // rather than racing the compile and pipeline build; the reload always settles, failing on a device
                    // loss or a released residency.
                    context.TextSession?.HoldWhile(
                        hold: () => ((node.ShaderReloadStatus is { State: "pending" } pending) && (pending.RequestId == request)),
                        released: deadlinePassed => (deadlinePassed
                            ? null
                            : Describe(status: node.ShaderReloadStatus, verb: "world.shaders.reload") with { IsError = (node.ShaderReloadStatus.State == "failed") })
                    );

                    return new CommandResult(Output: $"[world.shaders.reload: request={status.RequestId} pending directory={status.Directory} shared={status.Shared}]");
                } catch (Exception exception) when ((exception is ArgumentException or IOException or UnauthorizedAccessException)) {
                    return CommandResult.Error(output: $"[world.shaders.reload: {exception.Message}]");
                }
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.shaders.status",
            description: "Reports the most recent compiled SDF shader reload: request number, state (idle/pending/applied/unchanged/failed), generation, changed pipeline count, directory and failure reason. A request is complete only after pending changes to an outcome. Then one '[world.shaders.program: ...]' line for each authored program the residency shades or compiles: its identity, author name and state (specialized, standing, compiling or interpreted, with the failure that left it interpreted), after a '[world.shaders.tier: ...]' line. Each program line is followed by one '[world.shaders.kernel: ...]' line per specialized kernel its published unit holds, with what the driver reported about that pipeline: registers (vector registers a thread), waves (a SIMD runs at once, where the driver computes it), spilled registers, private and shared bytes and subgroup size, each where the driver reports it, or statistics=none (Direct3D 12, or a driver without VK_KHR_pipeline_executable_properties).",
            handler: (_, args) => {
                if (args.Count != 0) {
                    return CommandResult.Error(output: "[world.shaders.status: no arguments]");
                }
                if (renderProbe.Residency is not { } node) {
                    return new CommandResult(Output: "[world.shaders.status: renderer not ready]");
                }
                var reload = Describe(
                    status: node.ShaderReloadStatus,
                    verb: "world.shaders.status"
                );
                var lines = node.ShadeStatus.SelectMany(selector: static p => p.Kernels
                    .Select(selector: k => $"[world.shaders.kernel: name={p.Name} identity={p.Identity[..12]} kernel={k.Kernel} {(k.Statistics?.Summary() ?? "statistics=none")}]")
                    .Prepend(element: $"[world.shaders.program: identity={p.Identity} name={p.Name} state={p.State}{((p.Error is { } error) ? $" error={error}" : string.Empty)}]"));

                return reload with {
                    Output = string.Join(separator: '\n', values: lines.Prepend(element: TierLine(node: node)).Prepend(element: reload.Output)),
                };
            }
        );
    }

    // The tier line world.shaders.tier answers and world.shaders.status prints: the tier, the programs by state, the bins
    // lever and whether the views shade in bins now (the lever on and a program active, SdfWorldResidency.ShadesInBins).
    private static string TierLine(SdfWorldResidency node) {
        var programs = node.ShadeStatus;

        return $"[world.shaders.tier: {(node.InterpretShade ? "interpreted" : "automatic")} programs={programs.Count} specialized={programs.Count(static p => p.State == "specialized")} standing={programs.Count(static p => p.State == "standing")} compiling={programs.Count(static p => p.State == "compiling")} queued={programs.Count(static p => p.State == "queued")} failed={programs.Count(static p => p.State == "failed")} interpreted={programs.Count(static p => p.State == "interpreted")} bins={(node.BinShade ? "on" : "off")} binned={(node.ShadesInBins ? "yes" : "no")}]";
    }

    // The status line world.shaders.status answers, and a settling session's world.shaders.reload answers as its hold ends.
    private static CommandResult Describe(SdfShaderReloadStatus status, string verb) => new(Output: $"[{verb}: request={status.RequestId} state={status.State} generation={status.Generation} pipelines={status.ChangedPipelines} directory={(status.Directory ?? "default")} shared={(status.Shared ?? "default")}{((status.Error is { } error)
        ? $" error={error}"
        : "")}]");
}
