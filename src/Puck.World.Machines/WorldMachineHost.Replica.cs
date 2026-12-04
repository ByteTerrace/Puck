using System.Collections.Frozen;
using System.Text.Json;
using Puck.Abstractions.Machines;

namespace Puck.World.Server;

// A client's copy of another authority's machines (WorldMachineReplica) is this host, started from the authority's
// image: each machine is created from the prepared bytes the image carries, so a replica opens no path and needs no
// content provider, and the image's runtimes are restored through the one restore every checkpoint takes.
public sealed partial class WorldMachineHost {
    /// <inheritdoc/>
    public Func<WorldMachineReplicaImage> BeginCaptureReplica(IReadOnlySet<string> withheld) {
        ArgumentNullException.ThrowIfNull(argument: withheld);
        var checkpoint = BeginCaptureCheckpoint();
        var kept = new HashSet<string>(comparer: StringComparer.Ordinal);
        var instances = new List<(WorldMachineReplicaInstance Instance, IReadOnlyDictionary<string, PreparedMachineAsset> Assets)>(capacity: m_instances.Count);

        foreach (var (name, instance) in m_instances.OrderBy(keySelector: static pair => pair.Key, comparer: StringComparer.Ordinal)) {
            if (withheld.Contains(item: name)) {
                continue;
            }
            var absent = ((instance.Lease as MachineLease.Running)?.AbsentContent ?? []);

            _ = kept.Add(item: name);
            // A lease's prepared assets are immutable, so the completion copies their bytes off the tick.
            instances.Add(item: (new WorldMachineReplicaInstance(
                Assets: [],
                Configuration: WithoutFields(configuration: instance.Declaration.Configuration, fieldPaths: absent).GetRawText(),
                ContentSelection: instance.ContentSelection,
                Engine: instance.Declaration.Engine,
                GatedOff: m_gatedOff.Contains(item: name),
                Name: name,
                Running: instance.Declaration.Running,
                Unattended: m_unattended.Contains(item: name)
            ), instance.Lease.Assets));
        }

        return () => {
            var host = checkpoint();

            return new WorldMachineReplicaImage(
                Host: (host with { Instances = [.. host.Instances.Where(predicate: row => kept.Contains(item: row.Name))] }),
                Instances: [.. instances.Select(selector: static row => row.Instance with {
                    Assets = [.. row.Assets.OrderBy(keySelector: static pair => pair.Key, comparer: StringComparer.Ordinal).Select(selector: static pair => new WorldMachineReplicaAsset(
                        ContentHash: pair.Value.ContentHash,
                        FieldPath: pair.Key,
                        Image: pair.Value.Image.ToArray(),
                        ImageHash: pair.Value.ImageHash,
                        Path: pair.Value.Path,
                        Role: pair.Value.Role
                    ))],
                })]
            );
        };
    }
    /// <inheritdoc/>
    public void AdoptReplica(WorldMachineReplicaImage image) {
        ArgumentNullException.ThrowIfNull(argument: image);
        ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
        if (m_instances.Count > 0) {
            throw new InvalidOperationException(message: "a machine host copies another's machines only while it holds none");
        }

        var rows = image.Host.Instances.ToDictionary(keySelector: static row => row.Name, comparer: StringComparer.Ordinal);
        var created = new List<MachineLease.Running>();

        try {
            foreach (var row in image.Instances) {
                if (!Catalog.Engines.TryGetValue(key: row.Engine, value: out var engine)) {
                    throw new InvalidDataException(message: $"machine '{row.Name}' runs engine '{row.Engine}', which this process does not have");
                }
                if (!rows.TryGetValue(key: row.Name, value: out var checkpoint)) {
                    throw new InvalidDataException(message: $"machine '{row.Name}' has no runtime image");
                }

                using var parsed = JsonDocument.Parse(json: row.Configuration);
                var configuration = parsed.RootElement.Clone();
                var declaration = new WorldMachine(Configuration: configuration, Engine: row.Engine, Name: row.Name, Running: row.Running);
                MachineLease lease;

                if (checkpoint.Kind == WorldMachineCheckpointKind.Refused) {
                    lease = new MachineLease.Refused(generation: checkpoint.Generation, reason: $"Machine '{row.Name}' is refused on its authority");
                } else {
                    var assets = row.Assets.ToFrozenDictionary(
                        comparer: StringComparer.Ordinal,
                        elementSelector: static asset => new PreparedMachineAsset(asset.Path, asset.Image, asset.ContentHash, asset.Image, null, asset.Role, asset.ImageHash),
                        keySelector: static asset => asset.FieldPath
                    );
                    var running = Start(
                        absentContent: [],
                        engine: engine,
                        generation: checkpoint.Generation,
                        request: new MachineCreationRequest(Assets: assets, AudioSampleRate: AudioSampleRate, Configuration: configuration)
                    );

                    created.Add(item: running);
                    lease = running;
                }
                m_instances[row.Name] = new MachineInstance(declaration, lease, FrozenDictionary<string, MachineMemoryAddress>.Empty) {
                    ContentSelection = row.ContentSelection,
                };
                GateRunning(attended: !row.Unattended, instance: row.Name, runs: !row.GatedOff);
            }
            // The replica's screens are the delivered world's; the image's slots and links name the authority's, so only
            // those this host declares are restored.
            RestoreCheckpoint(checkpoint: image.Host with {
                Links = [.. image.Host.Links.Where(predicate: link => link.Members.All(predicate: m_slots.ContainsKey))],
                Slots = [.. image.Host.Slots.Where(predicate: slot => m_slots.ContainsKey(key: slot.Index))],
            });
        } catch {
            m_instances.Clear();
            foreach (var running in created) {
                running.Runtime.Dispose();
            }
            throw;
        }
    }
    /// <inheritdoc/>
    public Func<IReadOnlyList<KeyValuePair<string, ulong>>> BeginCaptureDigests(IReadOnlySet<string>? withheld) {
        var captures = new List<(string Name, Func<byte[]> Capture)>(capacity: m_instances.Count);

        foreach (var (name, instance) in m_instances.OrderBy(keySelector: static pair => pair.Key, comparer: StringComparer.Ordinal)) {
            if ((withheld?.Contains(item: name) != true) && (instance.Lease is MachineLease.Running { Kind: WorldMachineCheckpointKind.Running, Runtime: IMachineCheckpointRuntime runtime })) {
                captures.Add(item: (name, runtime.BeginCaptureCheckpoint()));
            }
        }

        // Each capture is ordered behind the work its runtime accepted before this call; waiting for them and hashing run
        // on whichever thread asks.
        return () => {
            var digests = new KeyValuePair<string, ulong>[captures.Count];

            for (var index = 0; (index < digests.Length); index++) {
                digests[index] = new(key: captures[index].Name, value: WorldMachineRelay.Digest(runtimeState: captures[index].Capture()));
            }
            return digests;
        };
    }
}
