using System.Numerics;

using Puck.Abstractions.Machines;
using Puck.Audio.Mixing;
using Puck.SignedDistance;

namespace Puck.World.Client;

/// <summary>The narrow slice of the composition root's audio director a frame source drives every produced frame —
/// reconcile against the delivered definition, resolve a speaker's live gizmo pose, bind the machine-audio source
/// resolver, and publish this frame's mixed snapshot. Declared here so a Client-side type can hold the director
/// without naming the root's concrete type, as <see cref="IWorldScreenPresenter"/> does for screen presentation. Extends
/// <see cref="IWorldAudioCueSink"/> rather than re-declaring <c>SubmitCue</c> — a frame source's need is that seam's
/// need plus these four.</summary>
public interface IWorldAudioFrameFeed : IWorldAudioCueSink {
    /// <summary>Selects the first view's routed audio, or returns to the local world.</summary>
    void PresentRoutedAudio(WorldSessionMirror? mirror) { }
    /// <summary>Gets or sets the per-screen audio-machine source resolver a frame source binds once, at composition,
    /// so a booted/ejected/live-swapped machine self-heals the next published snapshot.</summary>
    Func<string, string, IAudioMachine?>? MachineSourceResolver { get; set; }
    /// <summary>Marks live machine audio bindings dirty after a machine lifecycle change, so the next publish rebinds
    /// them without polling on steady frames.</summary>
    void InvalidateMachineBindings() { }

    /// <summary>Resolves this frame's listener and emitter poses and publishes one mixed snapshot.</summary>
    /// <param name="transforms">The frame's packed dynamic transforms.</param>
    /// <param name="seats">The per-slot resolved view-camera poses (the listener policy's candidates).</param>
    /// <param name="deltaSeconds">The clock advance since the previous publish.</param>
    AudioSnapshot Publish(ReadOnlySpan<DynamicTransform> transforms, ReadOnlySpan<WorldSeatCameraPose> seats, float deltaSeconds);
    /// <summary>Gets where the latest publish placed the listener, in world space, or <see langword="null"/> before the
    /// first.</summary>
    Vector3? ListenerPosition { get; }
    /// <summary>Gets or sets the listener's shelter (<c>listener.sheltered</c>), from zero in the open to one wholly
    /// covered, which a feed's <see cref="WorldSpeakerFeed.Open"/> and <see cref="WorldSpeakerFeed.Sheltered"/> shares
    /// follow from the next publish.</summary>
    float ListenerSheltered { get; set; }
    /// <summary>Reconciles the derived emitter table against a delivered definition.</summary>
    /// <param name="definition">The delivered definition.</param>
    void ReconcileSpeakers(WorldDefinition definition);
    /// <summary>Resolves a speaker row's live gizmo pose.</summary>
    /// <param name="speaker">The (possibly drag-composed) speaker row.</param>
    /// <param name="transforms">The frame's packed dynamic transforms.</param>
    /// <param name="position">The resolved world position.</param>
    /// <returns><see langword="false"/> when the anchor is unresolvable this frame.</returns>
    bool TryResolveSpeakerPose(WorldSpeaker speaker, ReadOnlySpan<DynamicTransform> transforms, out Vector3 position);
}
