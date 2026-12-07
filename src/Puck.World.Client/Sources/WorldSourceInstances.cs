using System.Buffers;
using System.Text.Json;
using Puck.Abstractions.Sources;
using Puck.Commands;
using Puck.Hosting;

namespace Puck.World.Client;

/// <summary>
/// The render-graph source instances a world's screens read: one external instance per distinct producer, machine or
/// probe source shown, whose package is <c>source.&lt;producer id&gt;</c> (<see cref="RenderGraphInstance.SourcePackage"/>)
/// and which carries the source's settings. Each instance is named by its content, its producer and the digest of its
/// settings (<see cref="WorldViewNames.Source"/>), so screens showing equal sources read one instance, which the scheduler
/// renders at most once a frame however many screens show it, and adding, removing or reordering screens renames no
/// source and never gives a name to other content. A producer source carries its settings object as the document spelled
/// it; a machine source is the <see cref="WorldImageProducerSettings.MachineId"/> source with <c>instance</c> and
/// <c>output</c> settings, and a probe source the <see cref="WorldImageProducerSettings.ProbeId"/> source with an
/// <c>id</c> setting, each with a <c>world</c> setting naming the world instance whose own host runs it: a machine or a
/// probe belongs to its world, so two worlds' equal rows are two instances. Every other arm (none, view, session, text)
/// is no source instance: a view and a session are rendered instances of their own. An instance's
/// <see cref="RenderGraphInstance.Handle"/> is its identity as a displayed source.
/// <para>A HUD frame that names a producer or probe source reads the same instance a screen showing that source reads
/// (<see cref="WithFrames"/>), so the two show one image; the overlay reads those instances by name
/// (<see cref="Frames"/>).</para>
/// </summary>
public sealed class WorldSourceInstances {
    private const string IdSetting = "id";
    private const string InstanceSetting = "instance";
    private const string OutputSetting = "output";
    private const string SeatSetting = "seat";
    private const string WorldSetting = "world";

    private readonly string?[] m_byScreen;

    private WorldSourceInstances(IReadOnlyList<RenderGraphInstance> instances, string?[] byScreen, IReadOnlyList<string> frames) {
        Instances = instances;
        m_byScreen = byScreen;
        Frames = frames;
    }

    /// <summary>Gets a set with no source instance.</summary>
    public static WorldSourceInstances Empty { get; } = new(byScreen: [], frames: [], instances: []);
    /// <summary>Gets the source instances in the order of the first screen showing each, then the HUD frames'.</summary>
    public IReadOnlyList<RenderGraphInstance> Instances { get; }
    /// <summary>Gets the names of the source instances a HUD frame reads, which the overlay reads.</summary>
    public IReadOnlyList<string> Frames { get; }

    /// <summary>Returns the source instance a source of a world reads, as a screen showing it would.</summary>
    /// <param name="source">The source.</param>
    /// <param name="world">The name of the world instance whose own hosts run a machine or probe source.</param>
    /// <returns>The instance, or <see langword="null"/> for an arm no source instance reads (none, a view, a session,
    /// text).</returns>
    /// <exception cref="ArgumentException"><paramref name="world"/> is empty.</exception>
    public static RenderGraphInstance? InstanceOf(WorldScreenSource? source, string world) {
        ArgumentException.ThrowIfNullOrEmpty(argument: world);

        return ((ReadThrough(source: source, world: world) is { } read)
            ? RenderGraphInstance.Source(
                name: WorldViewNames.Source(producer: read.Producer, settings: read.Settings),
                producer: read.Producer,
                settings: read.Settings
            )
            : null);
    }
    /// <summary>Returns a camera source with a seat it leaves unnamed filled in, so the instance it reads names the seat
    /// whose device it films; any other source as it is.</summary>
    /// <param name="source">The source.</param>
    /// <param name="seat">The 1-based seat an unnamed camera seat resolves to.</param>
    /// <returns>The source.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    public static WorldScreenSource InSeat(WorldScreenSource source, int seat) {
        ArgumentNullException.ThrowIfNull(argument: source);

        if ((source is not WorldScreenSource.Producer { Id: WorldImageProducerSettings.CameraId } camera) || ((camera.Settings is { } named) && named.ContainsKey(key: SeatSetting))) {
            return source;
        }

        var settings = new Dictionary<string, JsonElement>(comparer: StringComparer.Ordinal);

        foreach (var (name, value) in (camera.Settings ?? new Dictionary<string, JsonElement>())) { settings[name] = value; }
        using (var document = JsonDocument.Parse(json: seat.ToString(provider: System.Globalization.CultureInfo.InvariantCulture))) {
            settings[SeatSetting] = document.RootElement.Clone();
        }

        return (camera with { Settings = settings });
    }
    /// <summary>Returns these instances with the HUD frames' joined after every one they lack by name, recorded as what
    /// the overlay reads.</summary>
    /// <param name="frames">The source instances HUD frames read.</param>
    /// <returns>The combined set, or this set itself when it has no frames and none is given.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frames"/> is <see langword="null"/>.</exception>
    public WorldSourceInstances WithFrames(IReadOnlyList<RenderGraphInstance> frames) {
        ArgumentNullException.ThrowIfNull(argument: frames);

        if ((frames.Count == 0) && (Frames.Count == 0)) {
            return this;
        }

        var combined = new List<RenderGraphInstance>(collection: Instances);

        foreach (var frame in frames) {
            if (!Holds(instances: combined, name: frame.Name)) { combined.Add(item: frame); }
        }

        return new WorldSourceInstances(byScreen: m_byScreen, frames: [.. frames.Select(selector: static frame => frame.Name)], instances: combined);
    }

    private static JsonElement Text(string value) {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(bufferWriter: buffer)) {
            writer.WriteStringValue(value: value);
        }

        using var document = JsonDocument.Parse(utf8Json: buffer.WrittenMemory);

        return document.RootElement.Clone();
    }
    private static string? TextOf(IReadOnlyDictionary<string, JsonElement>? settings, string name) => (((settings is not null) && settings.TryGetValue(
        key: name,
        value: out var value
    ) && (value.ValueKind == JsonValueKind.String))
        ? value.GetString()
        : null
    );
    // The producer id and settings a source of a world is read through, or null for an arm no source instance reads.
    private static (string Producer, IReadOnlyDictionary<string, JsonElement>? Settings)? ReadThrough(WorldScreenSource? source, string world) => source switch {
        WorldScreenSource.Producer producer => (producer.Id, producer.Settings),
        WorldScreenSource.Machine machine => (WorldImageProducerSettings.MachineId, new Dictionary<string, JsonElement>(comparer: StringComparer.Ordinal) {
            [InstanceSetting] = Text(value: machine.Instance),
            [OutputSetting] = Text(value: machine.Output),
            [WorldSetting] = Text(value: world),
        }),
        WorldScreenSource.Probe probe => (WorldImageProducerSettings.ProbeId, new Dictionary<string, JsonElement>(comparer: StringComparer.Ordinal) {
            [IdSetting] = Text(value: probe.Id),
            [WorldSetting] = Text(value: world),
        }),
        _ => null,
    };

    /// <summary>Derives the source instances one world's screens read.</summary>
    /// <param name="shown">The source each screen shows, by 0-based screen index, or <see langword="null"/> for a screen
    /// showing none.</param>
    /// <param name="world">The name of the world instance the screens stand in, whose own hosts run their machines and
    /// probes.</param>
    /// <returns>The source instances and which one each screen reads.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="shown"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="world"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">Two different sources digest to one instance name.</exception>
    public static WorldSourceInstances Of(IReadOnlyList<WorldScreenSource?> shown, string world) {
        ArgumentNullException.ThrowIfNull(argument: shown);
        ArgumentException.ThrowIfNullOrEmpty(argument: world);

        var instances = new List<RenderGraphInstance>();
        var byName = new Dictionary<string, RenderGraphInstance>(comparer: StringComparer.Ordinal);
        var byScreen = new string?[shown.Count];

        for (var screen = 0; (screen < shown.Count); screen++) {
            if (InstanceOf(
                source: shown[screen],
                world: world
            ) is not { } instance) {
                continue;
            }

            if (byName.TryGetValue(
                key: instance.Name,
                value: out var existing
            )) {
                // A name is its content's digest, so two contents under one name are a digest collision, which would
                // alias two images under one handle.
                if (
                    !string.Equals(
                        a: existing.SourceProducer,
                        b: instance.SourceProducer,
                        comparisonType: StringComparison.Ordinal
                    ) ||
                    !ImageSourceSettings.Equal(
                        left: existing.Settings,
                        right: instance.Settings
                    )
                ) {
                    throw new InvalidOperationException(message: $"Screen {screen}'s source and an earlier screen's differ, but both digest to the instance name '{instance.Name}'.");
                }
            } else {
                byName.Add(
                    key: instance.Name,
                    value: instance
                );
                instances.Add(item: instance);
            }

            byScreen[screen] = instance.Name;
        }

        return new WorldSourceInstances(
            byScreen: byScreen,
            frames: [],
            instances: instances
        );
    }
    /// <summary>Returns these source instances followed by every one of <paramref name="others"/> they lack by name, each
    /// screen reading what it read here.</summary>
    /// <param name="others">Source instances other screens read, such as those of a world a seat is presented in.</param>
    /// <returns>The combined instances, or this set itself when it already holds every one.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="others"/> is <see langword="null"/>.</exception>
    public WorldSourceInstances Including(IReadOnlyList<RenderGraphInstance> others) {
        ArgumentNullException.ThrowIfNull(argument: others);

        List<RenderGraphInstance>? combined = null;

        foreach (var other in others) {
            if (!Holds(
                instances: (combined ?? Instances),
                name: other.Name
            )) {
                (combined ??= [.. Instances]).Add(item: other);
            }
        }

        return ((combined is null)
            ? this
            : new WorldSourceInstances(
                byScreen: m_byScreen,
                frames: Frames,
                instances: combined
            ));
    }
    /// <summary>Returns whether an instance list holds an instance of a name.</summary>
    /// <param name="instances">The instances.</param>
    /// <param name="name">The name.</param>
    /// <returns><see langword="true"/> when an instance has the name.</returns>
    public static bool Holds(IReadOnlyList<RenderGraphInstance> instances, string name) {
        ArgumentNullException.ThrowIfNull(argument: instances);

        for (var index = 0; (index < instances.Count); index++) {
            if (string.Equals(
                a: instances[index].Name,
                b: name,
                comparisonType: StringComparison.Ordinal
            )) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Returns the screen source a source instance reads, rebuilt from its package and settings: the
    /// <see cref="WorldScreenSource.Producer"/>, <see cref="WorldScreenSource.Machine"/> or
    /// <see cref="WorldScreenSource.Probe"/> source it was derived from.</summary>
    /// <param name="instance">A source instance.</param>
    /// <returns>The source, or <see langword="null"/> when <paramref name="instance"/> is no source, or a machine or
    /// probe source whose settings lack a member that source names.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> is <see langword="null"/>.</exception>
    public static WorldScreenSource? SourceOf(RenderGraphInstance instance) {
        ArgumentNullException.ThrowIfNull(argument: instance);

        return instance.SourceProducer switch {
            null => null,
            WorldImageProducerSettings.MachineId => (((TextOf(name: InstanceSetting, settings: instance.Settings) is { } machine) && (TextOf(name: OutputSetting, settings: instance.Settings) is { } output))
                ? new WorldScreenSource.Machine(
                    Instance: machine,
                    Output: output
                )
                : null),
            WorldImageProducerSettings.ProbeId => ((TextOf(name: IdSetting, settings: instance.Settings) is { } probe)
                ? new WorldScreenSource.Probe(Id: probe)
                : null),
            var producer => new WorldScreenSource.Producer(
                Id: producer,
                Settings: instance.Settings
            ),
        };
    }
    /// <summary>Returns the world instance whose own host runs a machine or probe source instance.</summary>
    /// <param name="instance">A source instance.</param>
    /// <returns>The world instance's name, or <see langword="null"/> when <paramref name="instance"/> is no machine or
    /// probe source.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> is <see langword="null"/>.</exception>
    public static string? WorldOf(RenderGraphInstance instance) {
        ArgumentNullException.ThrowIfNull(argument: instance);

        return ((instance.SourceProducer is WorldImageProducerSettings.MachineId or WorldImageProducerSettings.ProbeId)
            ? TextOf(
                name: WorldSetting,
                settings: instance.Settings
            )
            : null);
    }
    /// <summary>Returns the handle of the source instance a screen reads.</summary>
    /// <param name="screen">The 0-based screen index.</param>
    /// <returns>The instance's <see cref="RenderGraphInstance.Handle"/>, or <see langword="null"/> when the screen reads
    /// no source instance or is out of range.</returns>
    public SourceHandle? HandleOf(int screen) => ((InstanceOf(screen: screen) is { } name)
        ? SourceHandle.Producer(name: name)
        : null
    );
    /// <summary>Returns the name of the source instance a screen reads.</summary>
    /// <param name="screen">The 0-based screen index.</param>
    /// <returns>The instance name, or <see langword="null"/> when the screen reads no source instance or is out of
    /// range.</returns>
    public string? InstanceOf(int screen) => (((screen >= 0) && (screen < m_byScreen.Length))
        ? m_byScreen[screen]
        : null
    );
}
