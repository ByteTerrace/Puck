using System.Globalization;
using System.Text;
using Puck.Abstractions.Gpu;

namespace Puck.Shaders;

/// <summary>
/// The members a pass interface declares when its kernels count their own work (<see cref="GpuWork.KernelKinds"/>) into
/// their node's kernel counters (<see cref="GpuKernelCounters"/>): the pass's row and first named detail row, and the frame
/// slot's counter buffer, bound read-write in the pass group. Every generated include (<see cref="ShaderInterfaceHlsl"/>)
/// declares the counting functions: <c>puckCountWork(steps, texels)</c>, which reduces a compute thread group's counts in
/// groupshared memory and adds them once for the group (so every thread of the group must reach the call, a kernel never
/// returning ahead of it), and <c>puckCountFragmentWork(steps, texels)</c>, which sums a fragment stage's counts over the
/// wave's lanes that are not helper lanes, since a helper lane's atomics have no effect, and adds them from the first.
/// A pass whose row is <see cref="GpuKernelCounters.DisabledRow"/> branches out of each of them, and of
/// <c>puckCountShapes</c> and <c>puckCountRejectedHit</c>, before any wave, groupshared or atomic
/// work: the pass block's row is uniform across the dispatch, so the branch is too. A lane's add to the pass row goes
/// through <c>puckAddRowWork</c>, which tests the row before scaling it, since the disabled row's words wrap to indices
/// just below the buffer; a kernel counts through these functions and never scales the row itself.
/// <c>puckCountDetail</c> adds to a
/// named diagnostic row per active invocation, including divergent layer branches. <c>puckCountDependencyDetail</c>
/// reaches the same rows when the package requests runtime dependency counts independently of diagnostics.
/// <c>puckCountShapes</c> adds a group's primitive
/// evaluations to the pass row, and <c>puckCountRejectedHit()</c> adds one hit the mesh hit door rejected
/// (<see cref="GpuWork.MeshHitsRejected"/>) from the rejecting lane. <c>puckCountLights</c> adds a wave's
/// light visits (<see cref="GpuWork.LightsVisited"/>), face light visits (<see cref="GpuWork.FaceLightsVisited"/>)
/// and visits rejected at the receiver (<see cref="GpuWork.LightsWithoutResponse"/>) from its first lane. <c>puckCountShading(operations, lookups)</c> adds a
/// wave's authored shade program value executions (<see cref="GpuWork.ShadeOperations"/>) and cached environment reads
/// (<see cref="GpuWork.EnvironmentLookups"/>) the same way.
/// An interface that declares all
/// members gets their counting bodies, laid out as <see cref="GpuKernelCounters"/> reads the row back from the constants
/// generated beside them; any other interface, a document pass's among them, gets them empty. So a kernel counts
/// unguarded, and a package's kernel compiles as a document pass naming its source.
/// </summary>
public static class ShaderWorkCounters {
    /// <summary>The pass-block value holding the pass's row: its index in its node's planned passes
    /// (<see cref="GpuKernelCounterRow.Row"/>) (<c>uint</c>).</summary>
    public const string Row = "workCounterRow";
    /// <summary>The first named detail row, or zero when the pass has no named details.</summary>
    public const string DetailRow = "workCounterRowDetail";
    /// <summary>The frame slot's counter buffer, a read-write <c>uint</c> buffer the pass adds to.</summary>
    public const string Buffer = "workCounters";

    /// <summary>Gets the pass-block value <see cref="Row"/>, which a pass block laid out value by value lists among its
    /// values.</summary>
    public static ShaderInterfaceMember RowMember { get; } = ShaderInterfaceMember.Value(
        group: ShaderInterfaceGroup.Pass,
        name: Row,
        type: ShaderValueType.Uint
    );
    /// <summary>Gets the read-write buffer <see cref="Buffer"/>.</summary>
    public static ShaderInterfaceMember BufferMember { get; } = ShaderInterfaceMember.ReadWriteBuffer(
        element: ShaderValueType.Uint,
        group: ShaderInterfaceGroup.Pass,
        name: Buffer
    );
    /// <summary>Gets the pass-block value holding the first named detail row.</summary>
    public static ShaderInterfaceMember DetailRowMember { get; } = ShaderInterfaceMember.Value(
        group: ShaderInterfaceGroup.Pass, name: DetailRow, type: ShaderValueType.Uint);
    /// <summary>Gets the members a counting pass declares in its pass group.</summary>
    public static IReadOnlyList<ShaderInterfaceMember> Members { get; } = [RowMember, DetailRowMember, BufferMember];

    /// <summary>Indicates whether an interface declares every work counter member.</summary>
    /// <param name="shaderInterface">The interface.</param>
    /// <returns><see langword="true"/> when the interface's kernels count their own work.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="shaderInterface"/> is <see langword="null"/>.</exception>
    public static bool IsDeclaredBy(ShaderInterface shaderInterface) {
        ArgumentNullException.ThrowIfNull(argument: shaderInterface);

        return IsDeclaredBy(members: shaderInterface.Members);
    }
    /// <summary>Indicates whether a list declares every work counter member.</summary>
    /// <param name="members">The members, such as a package's (<see cref="RenderGraphPackage.Members"/>).</param>
    /// <returns><see langword="true"/> when the members hold all counter declarations.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="members"/> is <see langword="null"/>.</exception>
    public static bool IsDeclaredBy(IReadOnlyList<ShaderInterfaceMember> members) {
        ArgumentNullException.ThrowIfNull(argument: members);

        return Members.All(predicate: member => members.Any(predicate: declared => (declared == member)));
    }

    // The counting functions every generated interface declares, after its declarations: an interface declaring the work
    // counters adds to them, and any other, a document pass's among them, declares the same functions empty. A kernel
    // therefore counts unguarded, and compiles alike as its package's pass and as a document pass naming its source.
    internal static void AppendHlsl(StringBuilder text, bool counts) {
        if (!counts) {
            _ = text.Append(value: """

                // This interface declares no work counters, so its passes count nothing: the counting functions a kernel calls
                // are declared empty, and a kernel written for a counting package compiles here unchanged.
                void puckCountWork(uint steps, uint texels) {
                }
                void puckCountDetail(uint detail, uint steps, uint texels, uint evaluations, uint hashes, uint loads) {
                }
                void puckCountDependencyDetail(uint detail, uint evaluations, uint loads) {
                }
                void puckCountShapes(uint shapes, uint gradients) {
                }
                void puckCountFragmentWork(uint steps, uint texels) {
                }
                void puckCountRejectedHit() {
                }
                void puckCountLights(uint visits, uint faces, uint withoutResponse) {
                }
                void puckCountShading(uint operations, uint lookups) {
                }

                """);

            return;
        }

        var number = static (int value) => value.ToString(provider: CultureInfo.InvariantCulture);

        _ = text.Append(value: $$"""

            // The pass's own work, added to its row of the node's kernel counters (GpuKernelCounters, which reads the rows
            // back): each counted kind in GpuWork.KernelKinds order, march steps, texels written, sky evaluations, sky hashes,
            // sky texture loads, shape evaluations, shape gradients, rejected mesh hits, light visits, face light visits, shade
            // program operations and environment lookups, as a 64-bit count in two words, low word first. An interface
            // declaring no work counters declares the same functions empty.
            static const uint PuckWorkRowWords = {{number(GpuKernelCounters.RowWords)}}u;
            static const uint PuckWorkDisabledRow = 0xFFFFFFFFu;
            static const uint PuckWorkStepsWord = 0u;
            static const uint PuckWorkTexelsWord = {{number(GpuKernelCounters.CountWords)}}u;
            static const uint PuckWorkSkyWord = {{number((2 * GpuKernelCounters.CountWords))}}u;
            static const uint PuckWorkSkyHashesWord = {{number((3 * GpuKernelCounters.CountWords))}}u;
            static const uint PuckWorkSkyTextureLoadsWord = {{number((4 * GpuKernelCounters.CountWords))}}u;
            static const uint PuckWorkShapesWord = {{number((GpuWork.KernelKinds.IndexOf(GpuWork.ShapesEvaluated) * GpuKernelCounters.CountWords))}}u;
            static const uint PuckWorkGradientsWord = {{number((GpuWork.KernelKinds.IndexOf(GpuWork.ShapeGradients) * GpuKernelCounters.CountWords))}}u;
            static const uint PuckWorkRejectedHitsWord = {{number((GpuWork.KernelKinds.IndexOf(GpuWork.MeshHitsRejected) * GpuKernelCounters.CountWords))}}u;
            static const uint PuckWorkLightsWord = {{number((GpuWork.KernelKinds.IndexOf(GpuWork.LightsVisited) * GpuKernelCounters.CountWords))}}u;
            static const uint PuckWorkFaceLightsWord = {{number((GpuWork.KernelKinds.IndexOf(GpuWork.FaceLightsVisited) * GpuKernelCounters.CountWords))}}u;
            static const uint PuckWorkLightsWithoutResponseWord = {{number((GpuWork.KernelKinds.IndexOf(GpuWork.LightsWithoutResponse) * GpuKernelCounters.CountWords))}}u;
            static const uint PuckWorkShadeOperationsWord = {{number((GpuWork.KernelKinds.IndexOf(GpuWork.ShadeOperations) * GpuKernelCounters.CountWords))}}u;
            static const uint PuckWorkEnvironmentLookupsWord = {{number((GpuWork.KernelKinds.IndexOf(GpuWork.EnvironmentLookups) * GpuKernelCounters.CountWords))}}u;
            // Adds to one count: the low word atomically, then the high word by one when that addition carries.
            void puckAddWork(uint word, uint amount) {
                if (amount == 0u) {
                    return;
                }

                uint before;

                InterlockedAdd({{Buffer}}[word], amount, before);

                if (before > (0xFFFFFFFFu - amount)) {
                    InterlockedAdd({{Buffer}}[word + 1u], 1u);
                }
            }
            // Adds to one count of the pass's own row, or nothing while the pass counts nothing. The disabled row's scaled
            // words wrap to indices just below the buffer, an out-of-bounds write a Vulkan device without robust buffer
            // access faults on, so every lane's add to the pass row passes this door, which tests the row before scaling.
            void puckAddRowWork(uint word, uint amount) {
                if (passGroup.{{Row}} == PuckWorkDisabledRow) {
                    return;
                }
                puckAddWork(((passGroup.{{Row}} * PuckWorkRowWords) + word), amount);
            }
            #if !defined(__SHADER_TARGET_STAGE) || (__SHADER_TARGET_STAGE == __SHADER_STAGE_COMPUTE)
            groupshared uint puckWorkGroupALo;
            groupshared uint puckWorkGroupAHi;
            groupshared uint puckWorkGroupBLo;
            groupshared uint puckWorkGroupBHi;
            groupshared uint puckWorkGroupLeader;
            // Reduces two counters across a compute thread group in groupshared memory so each group issues at most one
            // global atomic per non-zero counter word instead of one per wave. Every thread in the group must reach the call.
            void puckAddGroupWork(uint wordA, uint a, uint wordB, uint b) {
                uint waveA = WaveActiveSum(a);
                uint waveB = WaveActiveSum(b);

                if (WaveIsFirstLane()) {
                    uint ignored;

                    InterlockedExchange(puckWorkGroupALo, 0u, ignored);
                    InterlockedExchange(puckWorkGroupAHi, 0u, ignored);
                    InterlockedExchange(puckWorkGroupBLo, 0u, ignored);
                    InterlockedExchange(puckWorkGroupBHi, 0u, ignored);
                    InterlockedExchange(puckWorkGroupLeader, 0u, ignored);
                }
                GroupMemoryBarrierWithGroupSync();

                bool leader = false;

                if (WaveIsFirstLane()) {
                    uint prev;

                    InterlockedAdd(puckWorkGroupLeader, 1u, prev);
                    leader = (prev == 0u);
                    if (waveA != 0u) {
                        InterlockedAdd(puckWorkGroupALo, waveA, prev);
                        if (prev > (0xFFFFFFFFu - waveA)) {
                            InterlockedAdd(puckWorkGroupAHi, 1u);
                        }
                    }
                    if (waveB != 0u) {
                        InterlockedAdd(puckWorkGroupBLo, waveB, prev);
                        if (prev > (0xFFFFFFFFu - waveB)) {
                            InterlockedAdd(puckWorkGroupBHi, 1u);
                        }
                    }
                }
                GroupMemoryBarrierWithGroupSync();

                uint groupALo = 0u;
                uint groupAHi = 0u;
                uint groupBLo = 0u;
                uint groupBHi = 0u;

                if (leader) {
                    groupALo = puckWorkGroupALo;
                    groupAHi = puckWorkGroupAHi;
                    groupBLo = puckWorkGroupBLo;
                    groupBHi = puckWorkGroupBHi;
                }
                GroupMemoryBarrierWithGroupSync();

                if (leader) {
                    puckAddWork(wordA, groupALo);
                    if (groupAHi != 0u) {
                        InterlockedAdd({{Buffer}}[wordA + 1u], groupAHi);
                    }
                    puckAddWork(wordB, groupBLo);
                    if (groupBHi != 0u) {
                        InterlockedAdd({{Buffer}}[wordB + 1u], groupBHi);
                    }
                }
            }
            #endif
            // Adds an invocation's march steps and texels written to its pass's row: skips uniformly when counting is
            // disabled, otherwise reduces across the compute thread group in groupshared memory and adds once per group.
            void puckCountWork(uint steps, uint texels) {
                if (passGroup.{{Row}} == PuckWorkDisabledRow) {
                    return;
                }
            #if !defined(__SHADER_TARGET_STAGE) || (__SHADER_TARGET_STAGE == __SHADER_STAGE_COMPUTE)
                uint row = (passGroup.{{Row}} * PuckWorkRowWords);

                puckAddGroupWork((row + PuckWorkStepsWord), steps, (row + PuckWorkTexelsWord), texels);
            #endif
            }
            // Named rows are disjoint from the plain pass row; the ledger sums both once the submission completes.
            // The active lanes may name different rows (divergent layer evaluation): each distinct row among them in turn
            // sums its lanes' counts across the wave, and that row's first lane adds each sum, so a wave adds once a row
            // rather than once a lane. Every active lane stays in the loop, whose exit is a wave-uniform value: the waterfall
            // form (loop until WaveReadLaneFirst(detail) == detail, then break) leaves the other lanes in a loop with no side
            // effect, which DXC's -O3 assumes terminates, so it deletes the test and every lane adds into the first lane's row.
            // Each visit retires at least the lane holding the least pending row, so a wave's lanes are all retired within
            // WaveGetLaneCount() visits however the device groups them; the count bounds the loop on that alone, so it ends on
            // any device, whatever its wave width and whether or not its wave operations meet the lanes the code expects.
            void puckAddDetail(uint detail, uint steps, uint texels, uint evaluations, uint hashes, uint loads) {
                if (passGroup.{{DetailRow}} == 0u) {
                    return;
                }
                bool pending = true;
                uint visits = WaveGetLaneCount();

                [loop] for (uint visit = 0u; (visit < visits); visit++) {
                    uint next = WaveActiveMin(pending ? detail : 0xFFFFFFFFu);

                    if (next == 0xFFFFFFFFu) {
                        break;
                    }

                    bool mine = (pending && (detail == next));
                    uint waveSteps = WaveActiveSum(mine ? steps : 0u);
                    uint waveTexels = WaveActiveSum(mine ? texels : 0u);
                    uint waveEvaluations = WaveActiveSum(mine ? evaluations : 0u);
                    uint waveHashes = WaveActiveSum(mine ? hashes : 0u);
                    uint waveLoads = WaveActiveSum(mine ? loads : 0u);

                    if (WaveIsFirstLane()) {
                        uint row = ((passGroup.{{DetailRow}} + next) * PuckWorkRowWords);
                        puckAddWork((row + PuckWorkStepsWord), waveSteps);
                        puckAddWork((row + PuckWorkTexelsWord), waveTexels);
                        puckAddWork((row + PuckWorkSkyWord), waveEvaluations);
                        puckAddWork((row + PuckWorkSkyHashesWord), waveHashes);
                        puckAddWork((row + PuckWorkSkyTextureLoadsWord), waveLoads);
                    }
                    pending = (pending && !mine);
                }
            }
            void puckCountDetail(uint detail, uint steps, uint texels, uint evaluations, uint hashes, uint loads) {
                if (passGroup.{{Row}} != PuckWorkDisabledRow) {
                    puckAddDetail(detail, steps, texels, evaluations, hashes, loads);
                }
            }
            void puckCountDependencyDetail(uint detail, uint evaluations, uint loads) {
                // The consumer reads evaluations. Texture-load counts describe diagnostics only.
                puckAddDetail(detail, 0u, 0u, evaluations, 0u, ((passGroup.{{Row}} != PuckWorkDisabledRow) ? loads : 0u));
            }
            void puckCountShapes(uint shapes, uint gradients) {
                if (passGroup.{{Row}} == PuckWorkDisabledRow) {
                    return;
                }
            #if !defined(__SHADER_TARGET_STAGE) || (__SHADER_TARGET_STAGE == __SHADER_STAGE_COMPUTE)
                uint row = (passGroup.{{Row}} * PuckWorkRowWords);

                puckAddGroupWork((row + PuckWorkShapesWord), shapes, (row + PuckWorkGradientsWord), gradients);
            #endif
            }
            // Adds a fragment's march steps and texels written to its pass's row: skips uniformly when counting is disabled,
            // otherwise the wave sums its lanes that are not helper lanes, and the first of them adds each sum. A helper
            // lane counts nothing and never adds, whether or not the backend lets it take part in wave operations, since its
            // atomics have no effect.
            void puckCountFragmentWork(uint steps, uint texels) {
                if (passGroup.{{Row}} == PuckWorkDisabledRow) {
                    return;
                }
                bool counting = !IsHelperLane();
                uint waveSteps = WaveActiveSum(counting ? steps : 0u);
                uint waveTexels = WaveActiveSum(counting ? texels : 0u);

                if (counting && (WavePrefixCountBits(counting) == 0u)) {
                    puckAddRowWork(PuckWorkStepsWord, waveSteps);
                    puckAddRowWork(PuckWorkTexelsWord, waveTexels);
                }
            }
            // Adds one hit the mesh hit door rejected to its pass's row, from the rejecting lane alone: a rejection is rare
            // and may sit in divergent control flow, so it takes no wave operation.
            void puckCountRejectedHit() {
                puckAddRowWork(PuckWorkRejectedHitsWord, 1u);
            }
            // Adds the shade program operations and cached environment lookups a lane's shading made to its pass's row: both
            // sit in divergent shading, so the lane accumulates them and the wave sums them here, and the first lane adds the
            // sums. Every lane of the wave must reach the call.
            void puckCountShading(uint operations, uint lookups) {
                if (passGroup.{{Row}} == PuckWorkDisabledRow) {
                    return;
                }
                uint waveOperations = WaveActiveSum(operations);
                uint waveLookups = WaveActiveSum(lookups);

                if (WaveIsFirstLane()) {
                    puckAddRowWork(PuckWorkShadeOperationsWord, waveOperations);
                    puckAddRowWork(PuckWorkEnvironmentLookupsWord, waveLookups);
                }
            }
            // Adds the lights a lane's shading walks visited, and the face lights among them, to its pass's row: the wave
            // sums its lanes and the first adds the sums. Every lane of the wave must reach the call.
            void puckCountLights(uint visits, uint faces, uint withoutResponse) {
                if (passGroup.{{Row}} == PuckWorkDisabledRow) {
                    return;
                }
                uint waveVisits = WaveActiveSum(visits);
                uint waveFaces = WaveActiveSum(faces);
                uint waveWithoutResponse = WaveActiveSum(withoutResponse);

                if (WaveIsFirstLane()) {
                    puckAddRowWork(PuckWorkLightsWord, waveVisits);
                    puckAddRowWork(PuckWorkFaceLightsWord, waveFaces);
                    puckAddRowWork(PuckWorkLightsWithoutResponseWord, waveWithoutResponse);
                }
            }

            """);
    }
}
