using System.Numerics;
using Puck.Commands;
using Puck.Maths;
using Puck.World.Client;

namespace Puck.World;

/// <summary>Pointer adapter for the view state owned by each occupied seat: pointer motion turns the seat camera while
/// the seat holds <c>player.orbit</c> or <c>player.steer</c>, counted from the press that starts the drag to the release
/// that ends it (<see cref="WorldDragMotion"/>). The document framing a seat is the one its claim routes it to
/// (<see cref="WorldSeatAuthorityRouter.DefinitionOf"/>), never an authority's.</summary>
public sealed class WorldSeatViewInput : IWorldPointerConsumer {
    private readonly WorldClient m_client;
    private readonly WorldContacts m_contacts;
    private readonly WorldDragMotion m_drag;
    private readonly WorldPointer m_pointer;
    private readonly WorldSeatViewports m_viewports;
    private readonly PlayerRoster m_roster;
    private readonly WorldSeatAuthorityRouter m_seatRouter;

    /// <summary>Initializes a new instance of the <see cref="WorldSeatViewInput"/> class.</summary>
    /// <param name="client">The client whose delivered definition frames a seat with no claim.</param>
    /// <param name="roster">The roster whose seats' views turn.</param>
    /// <param name="pointer">The pointer whose drags turn them.</param>
    /// <param name="contacts">The contact store for bound cursor drags.</param>
    /// <param name="viewports">The presented bounds a stick cursor travels within.</param>
    /// <param name="seatRouter">The router whose claims name the document framing each seat.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public WorldSeatViewInput(WorldClient client, PlayerRoster roster, WorldPointer pointer, WorldSeatAuthorityRouter seatRouter, WorldSeatViewports viewports, WorldContacts contacts) {
        ArgumentNullException.ThrowIfNull(argument: client);
        ArgumentNullException.ThrowIfNull(argument: roster);
        ArgumentNullException.ThrowIfNull(argument: pointer);
        ArgumentNullException.ThrowIfNull(argument: seatRouter);
        ArgumentNullException.ThrowIfNull(argument: viewports);
        ArgumentNullException.ThrowIfNull(argument: contacts);
        m_contacts = contacts;
        m_pointer = pointer;
        m_viewports = viewports;
        m_client = client;
        m_roster = roster;
        m_seatRouter = seatRouter;
        m_drag = new WorldDragMotion(
            pointer: pointer,
            steering: IsSteering,
            turn: Turn
        );
        seatRouter.RouteChanged += OnLocationChanged;
    }

    private void OnLocationChanged(int slot) {
        m_roster.Seat(slot: slot)?.View.Reclamp(views: m_seatRouter.DefinitionOf(home: m_client.Definition, slot: slot).Views);
    }
    private void Turn(int slot, Vector2 motion) {
        if (m_roster.Seat(slot: slot) is not { } seat) {
            return;
        }

        var definition = m_seatRouter.DefinitionOf(home: m_client.Definition, slot: slot);
        var preference = Preference(
            definition: definition,
            slot: slot
        );

        seat.TurnLook(
            input: new Vector2(
                x: motion.X,
                y: -motion.Y
            ),
            yawScale: preference.YawSensitivity,
            pitchScale: preference.PitchSensitivity,
            preference: preference,
            views: definition.Views
        );
    }

    /// <summary>Gets the seat camera drag's motion gate, through which the drag commands apply their edges.</summary>
    public WorldDragMotion Drag => m_drag;
    /// <summary>Whether pointer motion steers the seat camera this frame — <c>player.orbit</c> or <c>player.steer</c> held.</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <returns><see langword="true"/> while the seat orbits or steers by pointer.</returns>
    public bool IsSteering(int slot) => ((m_roster.Seat(slot: slot) is { } seat) && (seat.Orbiting || seat.PointerSteering));
    /// <inheritdoc/>
    public void OnPointer(int slot) => m_drag.OnPointer(slot: slot);
    /// <summary>Advances a seat cursor from a carried axis. A press can also seed it at the view centre.
    /// A camera drag consumes relative travel even at the viewport edge.</summary>
    internal void DrivePointer(int slot, InputDeviceId device, Vector2 stick, CommandPhase? button = null) {
        if (button is CommandPhase.Completed or CommandPhase.Canceled) {
            if (!m_pointer.IsButtonDown(button: 0, slot: slot)) {
                return;
            }

            m_pointer.SetButton(button: 0, down: false, slot: slot);
            m_contacts.RecordPointer(
                phase: ((button == CommandPhase.Completed) ? ContactPhase.Up : ContactPhase.Cancel),
                pointer: m_pointer,
                slot: slot
            );
            OnPointer(slot: slot);
            return;
        }

        var view = m_viewports.Seat(slot: slot);
        if (!view.Present || ((stick == Vector2.Zero) && (button != CommandPhase.Started))) {
            return;
        }

        var size = (((m_viewports.ClientWidth > 0) && (m_viewports.ClientHeight > 0))
            ? new Vector2(x: m_viewports.ClientWidth, y: m_viewports.ClientHeight)
            : new Vector2(x: view.Width, y: view.Height));
        var origin = size * new Vector2(x: view.Region.X, y: view.Region.Y);
        var extent = size * new Vector2(x: view.Region.Width, y: view.Region.Height);
        var end = origin + Vector2.Max(value1: Vector2.Zero, value2: (extent - Vector2.One));
        var point = (m_pointer.HasPosition(slot: slot) ? m_pointer.Position(slot: slot) : (origin + extent * 0.5f));
        // Quadratic response for fine placement. At full deflection traverse one viewport height per second.
        var travel = extent.Y * (float)FixedTickConversion.ToSeconds(ticks: m_client.StepTicks);
        var delta = new Vector2(x: stick.X, y: -stick.Y) * (MathF.Min(val1: stick.Length(), val2: 1f) * travel);
        var position = Vector2.Clamp(max: end, min: origin, value1: (point + delta));

        m_pointer.SetPosition(device: device, fromBinding: true, position: position, slot: slot);
        if (button == CommandPhase.Started) {
            m_pointer.SetButton(button: 0, down: true, slot: slot);
            m_contacts.RecordPointer(phase: ContactPhase.Down, pointer: m_pointer, slot: slot);
        } else if (m_pointer.IsButtonDown(button: 0, slot: slot)) {
            m_contacts.RecordPointer(phase: ContactPhase.Move, pointer: m_pointer, slot: slot);
        }
        m_pointer.AddMotion(delta: delta, slot: slot);
        OnPointer(slot: slot);
    }
    /// <summary>Returns the look feel a seat turns with: its identity's, else the document's player defaults.</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <param name="definition">The document framing the seat.</param>
    /// <returns>The seat's camera feel.</returns>
    public WorldSeatCameraFeel Preference(int slot, WorldDefinition definition) =>
        (m_roster.Seat(slot: slot)?.Profile?.SeatLook ?? definition.PlayerDefaults.SeatLook);
}
