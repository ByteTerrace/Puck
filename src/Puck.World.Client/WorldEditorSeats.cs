using System.Numerics;
using Puck.Maths;

namespace Puck.World.Client;

/// <summary>What the pointer of one seat rests on: the point of the surface under it, in world space.</summary>
/// <param name="Point">The hit point, in world space.</param>
/// <param name="Normal">The surface's unit normal at the hit, or zero when the query gives none.</param>
/// <param name="Placement">The id of the placement whose solid the surface belongs to, in the world the field that
/// answered presents, or <see langword="null"/> when the surface is no placement's (a screen, a neighbouring world, a
/// creation with no bound) or the query names none.</param>
public readonly record struct WorldEditorPointerHit(Vector3 Point, Vector3 Normal, string? Placement = null);
/// <summary>The ray one seat aims along, in world space.</summary>
/// <param name="Origin">The ray's origin, on the seat camera's near plane.</param>
/// <param name="Direction">The ray's unit direction.</param>
public readonly record struct WorldEditorRay(Vector3 Origin, Vector3 Direction);
/// <summary>Each seat's tool state beyond the document: what its construction tool holds (the <c>build.*</c> verbs'
/// module, turn and brush), whether it shows the inspector, whether its view draws marks this frame (<c>marks</c>), the
/// height its following lattice last rode, and the probes the presentation answers its aim through. Presentation
/// state: nothing here reaches the simulation.</summary>
public sealed class WorldEditorSeats {
    private readonly Seat[] m_seats;

    /// <summary>Initializes a new instance of the <see cref="WorldEditorSeats"/> class with every seat at rest.</summary>
    public WorldEditorSeats() {
        m_seats = new Seat[PlayerRoster.MaxSlots];

        for (var slot = 0; (slot < m_seats.Length); slot++) {
            m_seats[slot] = new Seat();
        }
    }

    /// <summary>Gets or sets the probe the presentation asks for the ray a seat aims along, by slot: through its pointer
    /// when the pointer is over its view, otherwise through the middle of its view; <see langword="null"/> when the seat
    /// presents no view.</summary>
    public Func<int, WorldEditorRay?>? AimProbe { get; set; }
    /// <summary>Gets or sets the probe the presentation asks where a ray first meets the solid surfaces of the world a
    /// seat is presented in, by slot, ray (in that world's coordinates) and distance in world units; it answers
    /// <see langword="null"/> when the ray meets none, or the presentation has no queryable field for that world.</summary>
    public Func<int, WorldEditorRay, float, WorldEditorPointerHit?>? SurfaceProbe { get; set; }
    /// <summary>Gets or sets the probe that answers whether a seat's principal may edit placements, by slot;
    /// <see langword="null"/> answers that every seat may.</summary>
    public Func<int, bool>? EditProbe { get; set; }
    /// <summary>Gets a revision that moves whenever any seat's tool state moves.</summary>
    public long Revision { get; private set; }

    /// <summary>Returns the module a seat's construction tool holds in a document: the one it chose while the document
    /// still holds it as a module (<see cref="WorldBuildTargets.Modules"/>), else the document's first, so a tool
    /// picked up holds something.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="definition">The document.</param>
    /// <returns>The module, or <see langword="null"/> when the document has none.</returns>
    public WorldPrototype? HeldModuleOf(int slot, WorldDefinition definition) {
        var modules = WorldBuildTargets.Modules(definition: definition);
        var at = WorldBuildTargets.IndexOf(id: At(slot: slot).HeldModule, modules: modules);

        return ((at >= 0) ? modules[at] : modules.FirstOrDefault());
    }
    /// <summary>Steps the module a seat's tool holds through the document's modules, round the list.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="definition">The document.</param>
    /// <param name="steps">How many modules to step, negative for back.</param>
    /// <returns>The module now held, or <see langword="null"/> when the document has none.</returns>
    public WorldPrototype? CycleModule(int slot, WorldDefinition definition, int steps) {
        var modules = WorldBuildTargets.Modules(definition: definition);

        if (modules.Count == 0) {
            return null;
        }

        var at = Math.Max(val1: 0, val2: WorldBuildTargets.IndexOf(id: At(slot: slot).HeldModule, modules: modules));
        var next = modules[(int)(((long)at + steps).FloorModulo(modulus: modules.Count))];

        HoldModule(module: next.Id.Value, slot: slot);
        return next;
    }
    /// <summary>Makes a seat's tool hold a module by its creation id.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="module">The creation id.</param>
    public void HoldModule(int slot, string module) { At(slot: slot).HeldModule = module; Moved(); }
    /// <summary>Returns the turn a seat's tool holds its module at, from zero; a socket reads it round its own
    /// turns.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <returns>The turn.</returns>
    public int HeldTurnOf(int slot) => At(slot: slot).HeldTurn;
    /// <summary>Turns the module a seat's tool holds by whole steps.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="steps">The steps, negative for back.</param>
    public void TurnHeld(int slot, int steps) { At(slot: slot).HeldTurn += steps; Moved(); }
    /// <summary>Returns the brush name a seat's tool digs with, or <see langword="null"/> for each dig's first.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <returns>The brush name.</returns>
    public string? BrushOf(int slot) => At(slot: slot).Brush;
    /// <summary>Sets the brush a seat's tool digs with, by name; <see langword="null"/> for each dig's first.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="brush">The brush name.</param>
    public void SetBrush(int slot, string? brush) { At(slot: slot).Brush = brush; Moved(); }
    /// <summary>Reads whether the seat shows its presentation inspector.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool InspectorEnabled(int slot) => At(slot: slot).Inspector;
    /// <summary>Enables or hides a seat's presentation inspector without changing the document.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="enabled">Whether it shows.</param>
    public void SetInspector(int slot, bool enabled) { At(slot: slot).Inspector = enabled; Moved(); }
    /// <summary>Returns whether a seat's view drew marks the last frame it was composed (<see cref="WorldMarks"/>), as an
    /// editing seat's does: its pointer picks every frame, not only when asked.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <returns><see langword="true"/> when it did.</returns>
    public bool Marked(int slot) => At(slot: slot).Marked;
    /// <summary>Records whether a seat's view draws marks this frame.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="marked">Whether it does.</param>
    public void SetMarked(int slot, bool marked) { At(slot: slot).Marked = marked; }
    /// <summary>Returns the placement a seat's mark ring stood about the last frame its view was composed: its marks
    /// row's selection, which the inspector reports.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <returns>The placement's id, or <see langword="null"/> for none.</returns>
    public string? MarkedPlacement(int slot) => At(slot: slot).MarkedPlacement;
    /// <summary>Records the placement a seat's mark ring stands about this frame.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="placement">The placement's id, or <see langword="null"/> for none.</param>
    public void SetMarkedPlacement(int slot, string? placement) { At(slot: slot).MarkedPlacement = placement; }
    /// <summary>Returns the height a seat's following lattice rides: the last surface height its aim met, so the plane
    /// holds while the aim meets nothing.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="height">The surface height its aim meets now, or <see langword="null"/> when it meets none.</param>
    /// <param name="fallback">The height to ride before the aim has met any surface.</param>
    /// <returns>The height.</returns>
    public float Follow(int slot, float? height, float fallback) {
        var seat = At(slot: slot);

        if (height is { } now) { seat.FollowedHeight = now; }
        return (seat.FollowedHeight ?? fallback);
    }
    /// <summary>Returns whether a seat may not edit placements (<see cref="EditProbe"/>).</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <returns><see langword="true"/> when it may not.</returns>
    public bool IsReadOnly(int slot) => ((EditProbe is { } probe) && !probe(arg: slot));
    /// <summary>Forgets everything one seat chose, as a seat leaving does.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    public void Reset(int slot) {
        m_seats[slot] = new Seat();
        Moved();
    }

    private Seat At(int slot) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(other: m_seats.Length, value: slot);

        return m_seats[slot];
    }
    private void Moved() => Revision++;

    private sealed class Seat {
        public string? Brush;
        public float? FollowedHeight;
        public string? HeldModule;
        public int HeldTurn;
        public bool Inspector;
        public bool Marked;
        public string? MarkedPlacement;
    }
}
