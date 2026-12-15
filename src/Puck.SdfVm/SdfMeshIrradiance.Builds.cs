using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Puck.Abstractions;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    // A build of the trace scene from a frame's static draws (StartSceneBuild): a job of the volume's at Lighting, or the
    // body a lighting-converged frame runs on its own thread at Frame (AwaitScene). The build is one unit: its parts fork on
    // the volume's pool (SdfMeshIrradianceScene.Build), and the pool measures a unit past its bound (JobOwner.UnitsOverBound).
    // Its input is fixed as it starts, under the gate: the draws (the volume's spare array, which no other build reads, one
    // build being in flight at a time), the meshes they left out, the scene it builds from under a claim of its own, and the
    // draws that scene was built from. What it makes is the job's until a staging lands it (LandScene) or it is dropped
    // (DropScene).
    private sealed class SceneBuildJob(SdfMeshIrradiance volume) : VolumeJob(rank: SceneRank, volume: volume) {
        public required SdfAppearance Appearance { get; init; }
        public required SdfMeshDraw[] Draws { get; init; }
        public required int Count { get; init; }
        public required int Floors { get; init; }
        public required bool HadScene { get; init; }
        public required MultisetDigest Key { get; init; }
        public required SdfMesh[] Omitted { get; init; }
        public required SdfMeshDraw[] PreviousDraws { get; init; }
        public required int PreviousCount { get; init; }
        public required double Since { get; init; }
        // The scene the build takes its geometry from, under the build's claim, until the build ends.
        public SdfMeshIrradianceScene? Previous;
        // What the build made: the scene, null where the account refused its storage, the change it makes and its
        // materials' emission digest, and the seconds it took.
        public SdfMeshIrradianceScene? Scene;
        public ChangeTree? Changed;
        public string Comparison = "";
        public ulong Eligibility;
        public double Seconds;

        protected override JobStep RunUnit(JobUnit unit) {
            Build(jobClass: JobClass.Lighting);
            return JobStep.Done;
        }
        public override void Land(ExceptionDispatchInfo? fault) => Volume.LandScene(fault: fault, job: this);
        public override void Drop() => Volume.DropScene(job: this);

        // Builds the scene, its parts forking at `jobClass`, and gives back its claim on the scene it built from.
        public void Build(JobClass jobClass) {
            var clock = Stopwatch.StartNew();

            // Move the claim before any work that can throw. Drop owns it only
            // while the job is queued, even if a worker faults during comparison.
            var previous = Previous;
            Previous = null;
            using (previous) {
                Scene = Volume.TryBuildScene(appearance: Appearance, counters: Volume.Counters, draws: new ArraySegment<SdfMeshDraw>(array: Draws, count: Count, offset: 0), jobClass: jobClass, previous: previous);
                if ((Scene is not null) && HadScene) {
                    var boxes = Volume.TraceChanges(PreviousDraws, Draws);
                    Changed = boxes is null ? null : ChangeTree.Of(boxes);
                    Volume.Counters.Add(CasterBoxes, boxes?.Count ?? 0);
                    if (SdfRowChecks.Enabled) {
                        var reference = Volume.ChangedBoxes(PreviousDraws.AsSpan(0, PreviousCount), Draws.AsSpan(0, Count));
                        var mismatches = Mismatches(boxes, reference);
                        Volume.Counters.Count(ChangesCompared);
                        if (mismatches > 0) { Volume.Counters.Count(ChangesMismatched); }
                        Comparison = $" multiset-changed={reference?.Count.ToString(CultureInfo.InvariantCulture) ?? "all"} mismatches={mismatches}";
                    }
                }
            }
            if (Scene is not { } scene) { return; }

            var counters = Volume.Counters;

            counters.Count(kind: Scenes);
            counters.Add(amount: scene.GeometriesBuilt, kind: GeometriesBuilt);
            counters.Add(amount: scene.GeometriesReused, kind: GeometriesReused);
            counters.Add(amount: scene.TrianglesBuilt, kind: TrianglesBuilt);
            counters.Add(amount: scene.DrawCount, kind: StaticDraws);
            counters.Add(amount: scene.EntryCount, kind: Entries);
            counters.Raise(kind: PeakEntries, value: scene.EntryCount);
            Eligibility = EligibilityOf(appearance: Appearance, materials: scene.Materials);
            Seconds = clock.Elapsed.TotalSeconds;
        }

        private static int Mismatches(List<Box>? observed, List<Box>? expected) {
            if (observed is null || expected is null) { return ReferenceEquals(observed, expected) ? 0 : 1; }
            var counts = new Dictionary<Box, int>();
            foreach (var box in observed) { counts[box] = counts.GetValueOrDefault(box) + 1; }
            foreach (var box in expected) { counts[box] = counts.GetValueOrDefault(box) - 1; }
            return counts.Values.Sum(static count => Math.Abs(count));
        }
    }
    // Lands a scene build, under the gate on the staging's thread: a fault is kept for the next frame that resolves its
    // scene to report (ThrowIfBuildFaulted); a refusal waits PendingSceneInterval and lets its snapshot's meshes go; a built
    // scene is installed, or, while a trace unit runs on the installed scene, waits for the last to end (EndUnit), so a
    // rebuild never drops a batch traced or relit against the scene it replaces.
    private void LandScene(SceneBuildJob job, ExceptionDispatchInfo? fault) {
        if (ReferenceEquals(objA: m_build, objB: job)) { m_build = null; }
        if (fault is not null) {
            DropScene(job: job);
            m_buildFault = fault.SourceException;
            return;
        }
        if (job.Scene is not { } scene) {
            m_sceneRefusedAt = Time.GetTimestamp();
            m_buildingKey = null;
            m_snapshotClaims.Update(draws: Array.Empty<SdfMeshDraw>());
            Array.Clear(array: job.Draws);
            return;
        }
        job.Scene = null;
        if (m_disposed) {
            scene.Dispose();
            return;
        }

        var install = new SceneInstall(Changed: job.Changed, Count: job.Count, Draws: job.Draws, Eligibility: job.Eligibility, Key: job.Key, Omitted: job.Omitted, Scene: scene);
        var held = (m_units > 0);

        if (held) { m_pendingInstall = install; } else { Install(install: install); }

        var changed = job.Changed;

        EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-gi] scene draws={job.Count} floors={job.Floors} omitted={job.Omitted.Length} triangles={scene.TriangleCount} geometries={scene.GeometryCount} built={scene.GeometriesBuilt} built-triangles={scene.TrianglesBuilt} reused={scene.GeometriesReused} retained-triangles={scene.TrianglesRetained} prefix-words={scene.PrefixWords} emitters={scene.Emitters.Length} changed={((changed is null) ? "all" : changed.Boxes.ToString(provider: CultureInfo.InvariantCulture))}{job.Comparison} change-nodes={(changed?.Nodes.Length ?? 0)} since={job.Since:0.0} seconds={job.Seconds:0.000} held={(held ? "units" : "none")}"));
    }
    // Drops a scene build whose result no staging will install (cancelled, faulted, or left as the volume is disposed): its
    // claim on the scene it would build from and what it built go, and a build in flight no longer holds the next one back.
    // Under the gate.
    private void DropScene(SceneBuildJob job) {
        if (ReferenceEquals(objA: m_build, objB: job)) {
            m_build = null;
            m_buildingKey = null;
        }
        job.Previous?.Dispose();
        job.Previous = null;
        job.Scene?.Dispose();
        job.Scene = null;
    }

    // A build of a scene of a frame's drawn static meshes for a diagnostic (DiagnosticScene), at the volume's last rank.
    private sealed class DrawnSceneJob(SdfMeshIrradiance volume) : VolumeJob(rank: DiagnosticRank, volume: volume) {
        public required List<SdfMeshDraw> Input { get; init; }
        public SdfMeshIrradianceScene? Previous;
        public SdfMeshIrradianceScene? Scene;

        protected override JobStep RunUnit(JobUnit unit) {
            using var previous = Previous;
            Previous = null;
            Scene = Volume.TryBuildScene(draws: Input, jobClass: JobClass.Lighting, previous: previous);
            return JobStep.Done;
        }
        public override void Land(ExceptionDispatchInfo? fault) {
            var volume = Volume;

            if (ReferenceEquals(objA: volume.m_drawnBuild, objB: this)) { volume.m_drawnBuild = null; }
            if ((fault is not null) || (Scene is not { } scene)) {
                Drop();
                if (fault is null) { volume.m_diagnosticRefusedAt = volume.Time.GetTimestamp(); }
                volume.m_drawnClaims.Update(draws: Array.Empty<SdfMeshDraw>());
                return;
            }
            Scene = null;
            volume.m_diagnosticRefusedAt = null;
            if (volume.m_disposed) {
                scene.Dispose();
                return;
            }
            volume.m_drawnScene?.Dispose();
            (volume.m_drawnScene, volume.m_drawnDraws) = (scene, [.. Input]);
        }
        public override void Drop() {
            if (ReferenceEquals(objA: Volume.m_drawnBuild, objB: this)) { Volume.m_drawnBuild = null; }
            Previous?.Dispose();
            Previous = null;
            Scene?.Dispose();
            Scene = null;
        }
    }

    // The preparation of the volume's words (PrepareVolume): their allocation and zero fill, and the reclaim of words
    // prepared before, off the staging's thread, as a job of the volume's, or on a lighting-converged frame's own thread
    // (AwaitVolume). What it reads is fixed as it starts, under the gate.
    private sealed class VolumePreparation(SdfMeshIrradiance volume) : VolumeJob(rank: VolumeRank, volume: volume) {
        public required int Words { get; init; }
        public required bool Device { get; init; }
        public required int Era { get; init; }
        public required bool Needed { get; init; }
        // The words prepared before, reclaimed as the preparation runs; what it made, and whether the account refused it.
        public VolumeWords? Discarded;
        public VolumeWords? Made;
        public bool Refused;

        protected override JobStep RunUnit(JobUnit unit) {
            Prepare();
            return JobStep.Done;
        }
        public override void Land(ExceptionDispatchInfo? fault) => Volume.LandVolume(fault: fault, job: this);
        public override void Drop() {
            if (ReferenceEquals(objA: Volume.m_volumeBuild, objB: this)) { Volume.m_volumeBuild = null; }
            Discarded?.Reclaim();
            Discarded = null;
            Made?.Reclaim();
            Made = null;
        }

        public void Prepare() {
            Discarded?.Reclaim();
            Discarded = null;
            if (!Needed) { return; }
            try {
                Made = new VolumeWords(allocator: Volume.m_allocator, device: Device, era: Era, owner: Volume.m_volumeOwner, words: Words);
            } catch (HostMemoryRefusedException) {
                Refused = true;
            }
        }
    }
    // Lands a preparation, under the gate on the staging's thread: words made for the replacement still owed, at its size,
    // where the trace runs and for its era, wait as the prepared volume for the staging that installs them
    // (TryReplaceVolume); others are reclaimed. A refusal holds the next preparation back by SdfGpuWork.DeferralRetry, and
    // so does a fault, which is reported.
    private void LandVolume(VolumePreparation job, ExceptionDispatchInfo? fault) {
        if (ReferenceEquals(objA: m_volumeBuild, objB: job)) { m_volumeBuild = null; }
        if ((fault is not null) || job.Refused) {
            job.Drop();
            m_volumeRefusedAt = Time.GetTimestamp();
            if (fault is not null) {
                EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-gi] the volume's words could not be prepared; retrying in {SdfGpuWork.DeferralRetry.TotalSeconds:0} s: {fault.SourceException.GetBaseException()}"));
            }
            return;
        }
        if (job.Made is not { } next) { return; }
        job.Made = null;
        m_volumeRefusedAt = 0;
        if (!m_disposed && m_volumeReplacementOwed && (job.Words == m_requestedVolumeWords) && Fits(volume: next, words: job.Words)) {
            m_preparedVolume?.Reclaim();
            m_preparedVolume = next;
            return;
        }
        next.Reclaim();
    }
}
