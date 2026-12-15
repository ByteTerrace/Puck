using Puck.Assets.Documents;
using System.Text.Json;
using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Sources;

namespace Puck.World;

/// <summary>
/// The signal carried by a <see cref="WorldScreen"/>'s lit face. A source declares which provider feeds a slot; the
/// engine resolves and samples it. The <c>$type</c> string is the JSON discriminator; a new source kind is a new
/// derived record plus its <see cref="JsonDerivedTypeAttribute"/> line.
/// </summary>
[JsonDerivedType(typeof(WorldScreenSource.None), typeDiscriminator: "none")]
[JsonDerivedType(typeof(WorldScreenSource.Machine), typeDiscriminator: "machine")]
[JsonDerivedType(typeof(WorldScreenSource.Producer), typeDiscriminator: "producer")]
[JsonDerivedType(typeof(WorldScreenSource.View), typeDiscriminator: "view")]
[JsonDerivedType(typeof(WorldScreenSource.Session), typeDiscriminator: "session")]
[JsonDerivedType(typeof(WorldScreenSource.Text), typeDiscriminator: "text")]
[JsonDerivedType(typeof(WorldScreenSource.Probe), typeDiscriminator: "probe")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record WorldScreenSource {
    // private protected (not private): WorldFrameSource — the intermediate arm below — derives from this type from
    // outside its body, so its own constructor needs a base() it can reach; private protected still confines every
    // arm to this assembly, matching the closed-hierarchy intent a bare private constructor states for the arms
    // nested directly here.
    private protected WorldScreenSource() {
    }

    /// <summary>No provider is bound — the engine shades the slot as dark glass, lit faintly by the sun.</summary>
    public sealed record None() : WorldScreenSource;
    /// <summary>A named machine output. The source is a consumer reference only: the named machine is prepared,
    /// advanced, and retired by the world's machine host independently of every display that samples it.</summary>
    /// <param name="Instance">The declared <see cref="WorldMachine.Name"/> instance.</param>
    /// <param name="Output">The provider video output name exposed by that instance.</param>
    public sealed record Machine(
        [property: DocumentName(WorldNameKind.Machine, WorldNameRole.Names)] string Instance,
        [property: DocumentText("a selector in the machine provider vocabulary")] string Output
    ) : WorldScreenSource;
    /// <summary>An image a registered producer makes, such as the test pattern, a QR code, a camera or a desktop
    /// capture, named by the producer's id rather than by a document kind, so a new producer needs no change here. The
    /// producer binds <paramref name="Settings"/> through its own settings shape and refuses a member it does not
    /// declare, by name; <see cref="WorldImageProducerSettings"/> holds the shapes of the producers the engine ships,
    /// and <see cref="WorldImageProducerVocabulary"/> holds every registered producer's shape. Two producer
    /// sources are equal when their ids and settings are, member for member.</summary>
    /// <param name="Id">The registered producer's id.</param>
    /// <param name="Settings">The producer's settings object, or <see langword="null"/> for its defaults. Omitted from
    /// the wire when null.</param>
    public sealed record Producer(
        [property: DocumentText("an image producer id")] string Id,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, JsonElement>? Settings = null
    ) : WorldFrameSource {
        /// <inheritdoc/>
        public bool Equals(Producer? other) {
            if (other is null) {
                return false;
            }

            if (ReferenceEquals(
                objA: this,
                objB: other
            )) {
                return true;
            }

            return (
                string.Equals(
                    a: Id,
                    b: other.Id,
                    comparisonType: StringComparison.Ordinal
                ) &&
                ImageSourceSettings.Equal(
                    left: Settings,
                    right: other.Settings
                )
            );
        }
        /// <inheritdoc/>
        public override int GetHashCode() => HashCode.Combine(
            value1: StringComparer.Ordinal.GetHashCode(obj: Id),
            value2: ImageSourceSettings.HashOf(settings: Settings)
        );
    }
    /// <summary>A named view from the presentation view stack, such as a monitor showing another camera's output.</summary>
    /// <param name="CameraName">The registered view name this slot samples.</param>
    public sealed record View([property: DocumentName(WorldNameKind.Camera, WorldNameRole.Names)] string CameraName) : WorldFrameSource;
    /// <summary>A declared probe's texture output — the frame a kind that declares an <c>output</c> writes each cycle
    /// (a relit camera frame, a mask), published like a camera feed. The probe must be a <c>probes</c> row of this
    /// document; whether its kind writes a texture is checked at boot against the kind's manifest.</summary>
    /// <param name="Id">The <c>probes[].id</c> whose output this slot shows.</param>
    public sealed record Probe([property: DocumentText("a probe id")] string Id) : WorldFrameSource;
    /// <summary>
    /// A live rendered view of another world, resolved through a <c>destinations</c> row (docs/architecture/worlds.md,
    /// "Observation and display"). The face/screen resolves the same resolver-owned identity a
    /// portal crossing at the same door would land in (<see cref="Puck.World.WorldSessionResolver"/>), attaches an
    /// observation lease to the resolved instance's server, and mirrors just enough of its delivered
    /// definition/snapshots to render its static authored geometry through <paramref name="CameraName"/> (or the
    /// destination's default projection). It never re-derives durability/scope/generation itself — those are the
    /// destination row's own facts.
    /// </summary>
    /// <remarks>
    /// <para>The projection renders the destination's authored static placement geometry (terrain, structures) plus
    /// every mirrored-active body, each posed from the destination's own previous/current snapshot pair at
    /// <c>WorldSessionMirror.InterpolationAlpha</c> — the destination's clock, never the host's presentation alpha
    /// (<c>Client.WorldSessionSceneEmitter</c>), and the destination's own screens, so a portal inside it shows its own
    /// destination, recursively to the presentation's <c>views.nestingDepth</c>; a session screen at that depth shows
    /// <paramref name="Fallback"/> instead. Creation text stays omitted until session delivery transports pinned font
    /// assets.</para>
    /// <para><b>Staged boundary — global scope only.</b> A <c>user</c>/<c>group</c>-scoped destination makes the
    /// resolved image viewer-dependent, and the shipped one-image-per-screen-index binding shows every viewer the
    /// same image — showing one viewer's world to everyone would be silently wrong, so a session face naming a
    /// non-global destination refuses at bind time by name rather than binding to an arbitrary viewer's resolution.
    /// Per-viewport binding is future work (docs/architecture/worlds.md, "User/group-scoped destinations make images
    /// viewer-dependent").</para>
    /// </remarks>
    /// <param name="Destination">The <see cref="Puck.World.WorldDestination.Name"/> this face/screen observes. Must
    /// resolve to a declared <c>destinations</c> row — an undeclared name refuses at boot (validated, like a portal
    /// facet's own <c>destination</c>).</param>
    /// <param name="CameraName">The destination's own placeable-camera name to render through, or
    /// <see langword="null"/> for its default projection (its first declared camera, else a fixed overview derived
    /// from its spawn points). Wire name <c>camera</c>. Validated only as non-empty when present at author time — the destination's own definition is not joined at boot (references
    /// assert naming intent, not reachability), so an unknown camera name is refused loudly at bind time instead,
    /// once the destination is actually resolved, falling back to the default projection rather than refusing the
    /// whole bind. Ignored under <see cref="WorldScreenProjection.Window"/> (see <paramref name="Projection"/>).</param>
    /// <param name="Projection">How the destination render projects onto this face (see <see cref="WorldScreenProjection"/>).
    /// Default <see cref="WorldScreenProjection.Camera"/> — unauthored worlds and every session facet authored before
    /// this member existed render byte-identically. Optional and trailing (the same widen-without-moving-existing-members
    /// shape <paramref name="CameraName"/> itself already follows). <see cref="WorldScreenProjection.Window"/> requires
    /// this same face's <see cref="WorldPlacementFace.Portal"/> to author <see cref="WorldPortalArrival.Mapped"/> with a
    /// <see cref="WorldPlacementPortal.Counterpart"/> — refused by name otherwise (see <see cref="WorldDefinitionValidator"/>);
    /// a top-level <c>screens</c> row or magazine entry carries no face to pair with, so <c>window</c> is refused there
    /// unconditionally.</param>
    /// <param name="Resolution">The offscreen target's <c>[width, height]</c> in pixels, or <see langword="null"/> for
    /// the default 160x144 panel (<c>Puck.World.Client.WorldViewInstances.DefaultSessionWidth</c> x
    /// <c>DefaultSessionHeight</c>). Each axis is validated within
    /// <c>1..WorldDefinitionValidator.MaxSurfaceDimension</c>. Refused under <see cref="WorldScreenProjection.Window"/>,
    /// which renders at the extent its glass covers on screen. Omitted from the wire when null.</param>
    /// <param name="Fallback">The colour the face shows, as <c>#RRGGBB</c>, whenever it has no view of its destination to
    /// draw: when the screen is as many screens deep as the presentation nests (<c>views.nestingDepth</c>), so two
    /// portals facing each other end on it, and while the destination refuses the session (<c>world.screens</c> names
    /// why); or <see langword="null"/> for black. Omitted from the wire when null.</param>
    /// <param name="Ripple">The opening's authored refraction and contact-ring style (<see cref="WorldOpeningRipple"/>).
    /// Presentation only (the shading reads the contacts and clock; nothing in the simulation depends on it). Requires
    /// <see cref="WorldScreenProjection.Window"/>. Absent disables rippling.</param>
    /// <param name="Attention">How far this surface's attention reaches (<see cref="WorldSessionAttention"/>): what the
    /// destination's host reads when it decides whether the destination steps. Absent watches the destination at any
    /// distance. Omitted from the wire when null.</param>
    /// <param name="WindowAdaptation">The share, in [0, 1], of its own exposure the opening carries: zero shows the
    /// physical unadapted radiance beyond the glass under the viewer's exposure, one shows the destination at its own
    /// exposure. Requires <see cref="WorldScreenProjection.Window"/>. Absent is zero.</param>
    /// <param name="FarProductBelow">The display pixels, finite and positive, under which the glass draws its
    /// destination's far product (the destination's <c>render.farProduct</c>) instead of the destination itself, so a
    /// window seen small from afar holds no residency of the world it shows. It is measured as the height the whole glass
    /// spans from the viewer's eye, and the window draws the world itself again once the glass spans this many pixels.
    /// Requires <see cref="WorldScreenProjection.Window"/>. Absent never draws the far product. Omitted from the wire
    /// when null.</param>
    public sealed record Session(
        [property: DocumentText("a destination name")] string Destination,
        [property: DocumentText("a camera name")]
        [property: JsonPropertyName("camera"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CameraName = null,
        WorldScreenProjection Projection = WorldScreenProjection.Camera,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldScreenResolution? Resolution = null,
        [property: DocumentText("a fallback color")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Fallback = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldOpeningRipple? Ripple = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldSessionAttention? Attention = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float WindowAdaptation = 0f,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? FarProductBelow = null
    ) : WorldScreenSource;
    /// <summary>Authored reading text on the screen face, rendered through the engine's glyph-decal tier
    /// (<c>Puck.SdfVm.SdfWorldTables.SetScreenDecal</c>): a fixed monospace cell grid sampled from the world's packed
    /// font atlas at shade time — the dense-text sibling of a creation's <c>textRuns</c>, which stamp marched
    /// <c>Glyph</c> geometry. Signs, plaques, books, and monitors author this; short sculptural lettering stays a
    /// text run. Requires the world to declare a text font catalog (<see cref="WorldDefinition.Text"/>); the decal
    /// bypasses the screen image pipeline, so no image source competes with it on the slot.</summary>
    /// <param name="Lines">The text rows, top-down; each row maps onto one grid row of cells (row-major, one scalar
    /// per cell — no kerning or shaping on this tier). State placeholders follow
    /// <c>{state.&lt;row&gt;[.&lt;key&gt;][.$target]}</c>; <c>{{</c> and <c>}}</c> escape literal braces.
    /// Rows must be declared Int, Fixed, Bool or Text; an absent cell displays empty. Expanded lines clip to the grid.</param>
    /// <param name="Font">The text catalog font name; <see langword="null"/> selects the catalog's default font.</param>
    /// <param name="Columns">The cell grid's column count, or <see langword="null"/> to fit the widest line. The grid
    /// (columns x rows) is capped by the engine's per-screen decal cell budget; inferred columns stop at that budget,
    /// including when a live placeholder grows
    /// (<c>Puck.SignedDistance.SdfScreenDecalLayout.MaxScreenDecalCells</c>).</param>
    /// <param name="Rows">The cell grid's row count, or <see langword="null"/> to fit the line count.</param>
    /// <param name="Foreground">The letter color as <c>#RRGGBB</c>, or <see langword="null"/> for white.</param>
    /// <param name="Background">The cell background color as <c>#RRGGBB</c>, or <see langword="null"/> for black.</param>
    public sealed record Text(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Template, WorldExportFacet.Binding)] IReadOnlyList<string> Lines,
        [property: DocumentText("a font name")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Font = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Columns = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Rows = null,
        [property: DocumentText("a color literal")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Foreground = null,
        [property: DocumentText("a color literal")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Background = null
    ) : WorldScreenSource;
}
/// <summary>The <see cref="WorldScreenSource"/> arms that produce a sampled frame — <see cref="WorldScreenSource.Producer"/>,
/// <see cref="WorldScreenSource.View"/> and <see cref="WorldScreenSource.Probe"/> — carrying its own
/// <see cref="JsonPolymorphicAttribute"/> over the same three discriminators (<c>producer</c>/<c>view</c>/<c>probe</c>)
/// their parent union uses, so a member declared as this narrower type round-trips the identical JSON a full
/// <see cref="WorldScreenSource"/> screen row does. A <see cref="WorldProbe"/> socket is the driving consumer: it plugs
/// one of these into each named input rather than the wider union, which would legally admit a decal, machine, text or
/// none source no probe kernel can sample.</summary>
[JsonDerivedType(typeof(WorldScreenSource.Producer), typeDiscriminator: "producer")]
[JsonDerivedType(typeof(WorldScreenSource.View), typeDiscriminator: "view")]
[JsonDerivedType(typeof(WorldScreenSource.Probe), typeDiscriminator: "probe")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record WorldFrameSource : WorldScreenSource {
    private protected WorldFrameSource() {
    }
}
/// <summary>An ordered set of sources one screen may show, plus the entry its selector starts on — the cycle primitive. A
/// selection is a pointer into this list; changing it never changes how many screen slots exist, so a magazine costs no
/// render envelope. Entries are the same closed <see cref="WorldScreenSource"/> vocabulary the declared source uses, so a
/// screen may rotate a cartridge, the webcam, and a jumbotron view through one slot.</summary>
/// <param name="Entries">The ordered source list (at least one entry).</param>
/// <param name="Selected">The 0-based entry the selector starts on (what <c>screen.select</c> advances from), not what the
/// screen boots showing — a screen always wakes on its declared <c>Source</c> (the one-live-console ceiling depends on
/// this). Live selection drifts from this and is folded back by <c>world.save</c> (see <c>Puck.World.Server.WorldSessionCapture</c>).</param>
/// <param name="Wrap">Whether advancing past the last entry returns to the first;
/// when false the selector clamps at both ends.</param>
public sealed record WorldScreenMagazine(IReadOnlyList<WorldScreenSource> Entries, int Selected = 0, bool Wrap = true);
/// <summary>One machine's cable-port declaration — the machine-tier home of cable linking. A cable is the SET of
/// declared machine sources naming the same cable name, derived by <see cref="WorldDefinition.MachineCableGroups"/>;
/// no port ever points at another port, so reciprocity holds by construction and a one-port cable is a validation
/// refusal rather than a dangling half-pair.</summary>
/// <param name="Name">The cable's stable kebab-case name, shared by every plugged port.</param>
/// <param name="Position">This machine's 0-based place in cable order — contiguous across the cable's ports
/// (validated), and what decides the linking engine's deterministic player order.</param>
public sealed record WorldMachineCable([property: DocumentText("a link-cable name")] string Name, int Position);
/// <summary>A cable-linked group of screens whose machines advance as one interleaved unit — derived from the
/// declared machine sources' cable ports (<see cref="WorldDefinition.MachineCableGroups"/>), never authored as a row
/// of its own. The binder steps the group,
/// never its members individually, so the engine's deterministic interleave — not the host's frame order — decides who
/// runs when. Every member must resolve to a machine from the same engine, and that engine must implement
/// <c>IMachineLinkingEngine</c>; a group whose members do not currently satisfy that is reported dormant, never silently
/// dropped.</summary>
/// <param name="Name">The cable's stable kebab-case name.</param>
/// <param name="Screens">The engine screen indices in cable order (2 or more, no duplicates).</param>
public sealed record WorldMachineCableGroup(string Name, IReadOnlyList<int> Screens);
/// <summary>The authored control state for the shared physical camera — one device-wide state across its color and
/// infrared streams — and the standard UVC camera/image controls
/// (pan/tilt/zoom, exposure, focus, color). Every member is optional: an ABSENT member leaves that control at the
/// device's own driver default (automatic where the device supports it), and a PRESENT member drives the control
/// manually at that value. The device remains authoritative — a value outside the device's reported range is clamped
/// (and step-snapped) at apply, a control the device lacks is skipped, and <c>screen.camera</c> reads the resulting
/// live state (each control's device range, mode, and current value) back over the pipe. Removing a previously
/// authored member restores that control's driver default on the next apply. Ranges are device-specific by design, so
/// validation admits any integer rather than guessing one device's envelope.</summary>
/// <param name="Pan">Horizontal framing offset (digital pan on webcams).</param>
/// <param name="Tilt">Vertical framing offset (digital tilt on webcams).</param>
/// <param name="Zoom">Magnification — on sensor-cropping webcams a region-of-interest zoom (e.g. 100..500 = 1x..5x on
/// a Logitech BRIO), which pairs with <paramref name="Pan"/>/<paramref name="Tilt"/> to frame a region.</param>
/// <param name="Exposure">Manual exposure time, typically log2 seconds (e.g. -5 = 1/32 s); absent = auto exposure.</param>
/// <param name="Focus">Manual focus distance; absent = autofocus.</param>
/// <param name="Brightness">Image brightness offset.</param>
/// <param name="Contrast">Image contrast.</param>
/// <param name="Saturation">Color saturation (0 is grayscale on most devices).</param>
/// <param name="Sharpness">Edge sharpening strength.</param>
/// <param name="Gain">Sensor gain (ISO-like amplification).</param>
/// <param name="WhiteBalance">Manual white-balance color temperature in kelvin; absent = auto white balance.</param>
/// <param name="BacklightCompensation">Backlight compensation (devices commonly report a 0..1 toggle).</param>
/// <param name="FieldOfView">The lens field of view in DEGREES — a vendor-extension control (hardware-verified on the
/// Logitech BRIO: discrete 90/78/65, a true sensor crop composing with <paramref name="Zoom"/>); the device snaps to
/// its nearest supported value, and a camera without the vendor unit skips it. Absent = the device default (widest).</param>
/// <param name="Vendor">Raw vendor-extension writes — byte-sized (selector, value) pairs on the device's vendor unit,
/// applied in order after the named controls. The engine assigns NO semantics: the author names the selector, the
/// device decides what it means (e.g. the BRIO's unconfirmed HDR candidate is selector 12), and a removed row is NOT
/// restored (its default is unknowable). <c>screen.camera</c> reads each authored selector back. Omitted from the
/// wire when null.</param>
public sealed record WorldCameraControls(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Pan = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Tilt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Zoom = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Exposure = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Focus = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Brightness = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Contrast = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Saturation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Sharpness = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Gain = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? WhiteBalance = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? BacklightCompensation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? FieldOfView = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldCameraVendorControl>? Vendor = null
);
/// <summary>One raw vendor-extension write on the shared camera (see <see cref="WorldCameraControls"/>'s
/// <c>Vendor</c> member): a byte-sized selector on the device's vendor unit and the value to write. Deliberately
/// semantics-free — the honest vocabulary for device controls no standard names.</summary>
/// <param name="Id">The vendor extension unit's control selector.</param>
/// <param name="Value">The byte value to write (0..255; the device clamps or refuses out-of-range writes).</param>
public sealed record WorldCameraVendorControl(int Id, int Value);
/// <summary>Which physical sensor a camera producer's source opens (<see cref="WorldCameraSettings.Sensor"/>).</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldCameraSensor>))]
public enum WorldCameraSensor : byte {
    /// <summary>The default color camera.</summary>
    Color,
    /// <summary>The infrared sensor camera a Windows Hello capable device exposes as its own capture device.</summary>
    Infrared,
}
/// <summary>A live screen feed's requested output policy. It belongs to the source declaration rather than the binder,
/// so two window captures can choose different extents and cadences. Camera extents are preferences because a physical
/// device remains authoritative for its negotiated format.</summary>
/// <param name="Width">Requested output width in pixels.</param>
/// <param name="Height">Requested output height in pixels.</param>
/// <param name="RefreshRateHz">Maximum pull/upload cadence; it must divide the engine time base exactly.</param>
public readonly record struct WorldFeedProfile(int Width, int Height, uint RefreshRateHz) {
    /// <summary>Gets the fallback used by runtime screen verbs that do not provide an authored source profile.</summary>
    public static WorldFeedProfile Default { get; } = new(
        Height: 240,
        RefreshRateHz: 30U,
        Width: 320
    );
}
/// <summary>The neutral pad element a <see cref="WorldKit.Pad"/> entry maps a channel onto. Named after the
/// engine-neutral <c>MachinePadState</c>'s own axis/button vocabulary; a pad entry picks exactly one.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldPadElement>))]
public enum WorldPadElement : byte {
    /// <summary>The left stick's X axis.</summary>
    LeftStickX,
    /// <summary>The left stick's Y axis.</summary>
    LeftStickY,
    /// <summary>The right stick's X axis.</summary>
    RightStickX,
    /// <summary>The right stick's Y axis.</summary>
    RightStickY,
    /// <summary>The left analog trigger.</summary>
    LeftTrigger,
    /// <summary>The right analog trigger.</summary>
    RightTrigger,
    /// <summary>The bottom face button.</summary>
    South,
    /// <summary>The right face button.</summary>
    East,
    /// <summary>The left face button.</summary>
    West,
    /// <summary>The top face button.</summary>
    North,
    /// <summary>The directional pad's up direction.</summary>
    DpadUp,
    /// <summary>The directional pad's down direction.</summary>
    DpadDown,
    /// <summary>The directional pad's left direction.</summary>
    DpadLeft,
    /// <summary>The directional pad's right direction.</summary>
    DpadRight,
    /// <summary>The left shoulder (bumper) button.</summary>
    LeftShoulder,
    /// <summary>The right shoulder (bumper) button.</summary>
    RightShoulder,
    /// <summary>The start/menu/plus button.</summary>
    Start,
    /// <summary>The back/select/view/minus button.</summary>
    Back,
}
/// <summary>The route policy a <see cref="WorldScreen"/> carries: whether a player may engage the screen, the activation
/// radius, whether engaging auto-boots the selected magazine entry, the world-event channels a gesture drives it
/// through, which channel ordinals a control application onto it reaches, and which kit's pad map gives those
/// channels their meaning at the machine. By default the route has no auto-boot or gesture channel, reaches every
/// channel, and forwards no pad input.</summary>
/// <param name="Engageable">Whether a player may engage this screen.</param>
/// <param name="EngageRadius">The world-unit radius a player must be inside to engage (meaningful only when
/// <paramref name="Engageable"/>). Validated finite and non-negative.</param>
/// <param name="AutoInsert">When set, engaging the screen first boots the selected magazine entry (the "walk over, press
/// the button, the screen lights" gesture), so the interaction is one act rather than an insert then an engage.</param>
/// <param name="CycleChannel">Channel for advancing the magazine selector.</param>
/// <param name="Channels">The declared channel names an application onto this screen reaches — a masked-out channel
/// keeps flowing to the source body's own pose (when the own-body application is retained) but never reaches this
/// screen. <see langword="null"/> (the default) reaches every declared channel. Omitted from the wire when null.</param>
/// <param name="Kit">The <see cref="WorldKit.Name"/> whose <see cref="WorldKit.Pad"/> map an application onto this
/// screen uses. A missing or empty map forwards no pad input. Omitted from the wire when null.</param>
/// <param name="Input">Where a pointer hit on the screen's source goes: <c>Presentation</c> for hover and highlight, or
/// <c>Simulation</c> for a pointer ray mapped in fixed point from this row, which a <c>$pointer:</c> rule read sees and
/// which aims the screen machine's light gun for a seat applied to the screen
/// (<see cref="WorldScreenMappings"/>). <c>Passthrough</c> is refused by name: host passthrough exists only for a source
/// the local user opened on their own machine, and a world document can never create one or send it input.
/// <see langword="null"/> (the default) is <c>Presentation</c>. Omitted from the wire when null.</param>
/// <param name="Ports">The machine input ports, by the provider's port names (<c>controls</c>, <c>controls-2</c>), that
/// seats engaged on this screen drive, one seat a port: the first seat to engage takes the first port no other seat on
/// the screen holds, the next the next, and leaving frees the port. Once every port is held the context button offers
/// the screen to no one, and an engage by name shares the first port (the cabinet's merged pad). The machine's ports
/// the list leaves out hold neutral input unless another screen routes to them. <see langword="null"/> (the default)
/// resolves only a machine with a sole input port, which seats one player through the context button and merges every
/// engage by name onto that port; a screen showing a machine with several is refused by name until its route names
/// them. Omitted from the wire when null.</param>
/// <param name="Display">How the window shows this screen to a seat engaged on it once its camera has framed the
/// picture: what surrounds the matte (<see cref="WorldScreenDisplay"/>). <see langword="null"/> (the default) is
/// <see cref="WorldScreenDisplay.Neutral"/>: a black matte. Omitted from the wire when null.</param>
/// <param name="PadPointer">How a local pad's sticks drive the pointer over this screen's framed picture while a seat
/// engaged on it frames a window capture (<see cref="WorldScreenPadPointer"/>). Only an engageable screen showing a
/// window capture may author it. <see langword="null"/> (the default) moves and scrolls nothing from a stick; a pad's
/// buttons still click and press keys. Omitted from the wire when null.</param>
/// <param name="Regions">The named rectangles of the face a <c>Simulation</c> screen's pointer read hit-tests
/// (<see cref="WorldPointerRegion"/>), or <see langword="null"/> for none. Only a <c>Simulation</c> route may author
/// them. Omitted from the wire when null.</param>
/// <param name="Interaction">Optional input edges for composing and releasing this route.</param>
/// <param name="Distance">Metric for measuring the route's reach.</param>
/// <param name="HolderOnly">Whether a carried screen is usable only by its current holder.</param>
/// <param name="Frames">The initial view followed by the views selected by successive frame commands. Omission keeps the room view.</param>
public readonly record struct WorldScreenRoute(
    bool Engageable,
    float EngageRadius,
    bool AutoInsert = false,
    [property: DocumentText("logical input channels")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CycleChannel = null,
    [property: DocumentText("logical input channels")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Channels = null,
    [property: DocumentText("a kit in the composed world")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Puck.Commands.SourceDestination? Input = null,
    [property: DocumentText("a selector in the machine provider vocabulary")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Ports = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldScreenDisplay? Display = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldScreenPadPointer? PadPointer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldPointerRegion>? Regions = null,
    WorldRouteInteraction? Interaction = null,
    WorldRouteDistance? Distance = null,
    bool HolderOnly = false,
    IReadOnlyList<WorldScreenEngagementFrame>? Frames = null
) {
    /// <summary>Gets a screen no player engages (the default for a passive display).</summary>
    public static WorldScreenRoute Passive { get; } = new WorldScreenRoute(
        Engageable: false,
        EngageRadius: 0f
    );
}
/// <summary>A view of an engaged screen and its surroundings.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldScreenEngagementFrame>))]
public enum WorldScreenEngagementFrame : byte {
    /// <summary>The seat's ordinary view.</summary>
    Room,
    /// <summary>The picture fitted to the seat's viewport.</summary>
    Picture,
    /// <summary>The screen's authored carried-device camera, when available.</summary>
    Held,
}
/// <summary>How the window shows a screen a seat engages once its camera has framed the picture: the seat's own camera
/// on the in-world screen, panned and zoomed until the picture fills the matte a desktop emulator would show it in, with
/// the fill colour around it. The scale, the matte and the screen's fidelity follow from the screen row, its source and
/// the window (<c>Puck.World.Client.WorldScreenFraming</c>), so this authors only what surrounds the picture; an
/// emulator-style border or filler image around the matte lands here as further members. Presentation only; nothing
/// here reaches the simulation.</summary>
/// <param name="Fill">The matte colour around the framed picture, as <c>#RRGGBB</c>, or <see langword="null"/> for
/// black.</param>
public sealed record WorldScreenDisplay(
    [property: DocumentText("a color literal")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Fill = null
) {
    /// <summary>The fill colour an unauthored <see cref="Fill"/> shows.</summary>
    public const string DefaultFill = "#000000";

    /// <summary>Gets the display an engaged screen shows that authors none: a black matte.</summary>
    public static WorldScreenDisplay Neutral { get; } = new();
}
/// <summary>How a local pad's sticks drive the pointer over an engaged window capture's framed picture, the way a
/// controller's desktop mode does: one stick moves the pointer and the other turns the wheel. A stick's deflection (its
/// length clamped to 1) is raised to <see cref="Curve"/>, so a small tilt places the pointer finely, and a held deflection
/// speeds up from <see cref="Speed"/> to <see cref="Speed"/> times <see cref="Boost"/> over <see cref="RampSeconds"/>.
/// Every speed is per second and integrated exactly over each frame's interval, so the distance covered does not depend
/// on the frame rate. Presentation only: nothing here reaches the simulation, and nothing here sends the window input,
/// which only the local user's own pad does (<c>Puck.World.Client.WorldSourcePassthrough</c>).</summary>
/// <param name="Speed">The pointer's speed at full deflection before any boost, in heights of the framed picture per
/// second. Positive.</param>
/// <param name="Curve">The exponent the deflection's length is raised to; 1 is a linear response. At least 1.</param>
/// <param name="Boost">The speed's multiplier once a deflection has been held for <paramref name="RampSeconds"/>, rising
/// linearly from 1 while it is held and back to 1 once the stick rests. At least 1.</param>
/// <param name="RampSeconds">How long a held deflection takes to reach <paramref name="Boost"/>; 0 applies it at once.
/// Non-negative.</param>
/// <param name="ScrollSpeed">The wheel's speed at full deflection of the scrolling stick, in wheel notches per second,
/// its deflection raised to <paramref name="Curve"/> too. Non-negative; 0 scrolls nothing.</param>
public sealed record WorldScreenPadPointer(float Speed, float Curve = 1f, float Boost = 1f, float RampSeconds = 0f, float ScrollSpeed = 0f);
/// <summary>A screen whose picture rides a creation's box wherever that creation is drawn: the screen's source shows on
/// the face of the box <see cref="Shape"/> its <see cref="Face"/> names (the front, author <c>-Z</c>, the side a body
/// holding it looks at, by default), whose half-extents are the picture's, every frame, and a seat engaged on the screen
/// frames the picture there. The box rides one of two anchors, and the author names exactly one:
/// <list type="bullet">
/// <item><description>a body's look (<see cref="Look"/>, and <see cref="Pose"/> or none): while a body wearing that
/// creation look holds the look's pose frame, the look's box shows the picture, so a rig's hold pose puts the device in
/// the body's hands; with no pose, the box shows it whenever the look is worn, as a device worn on the body
/// does;</description></item>
/// <item><description>a placement that rides a body (<see cref="Placements"/>, each an attached placement row): the first
/// listed row whose carrier is live and whose shown creation has the box shows the picture, so a device rides its
/// holder's hip in one row and their hands in another, a response choosing which shows it.</description></item>
/// </list>
/// While the anchor holds the box, the screen's own slab is not drawn and the box draws in the screen's material; while
/// it does not, a look-carried screen draws its slab where it is authored and a placement-carried one draws nothing (its
/// device is the placement's creation). A seat engaged on a carried screen starts on <paramref name="Camera"/>, a view
/// that shows the body holding the device, and a bound control toggles between that view and the framed picture
/// (<c>player.frame</c>). The authority engages a placement-carried screen for its holder alone, wherever the holder
/// stands, measuring the engage radius from the device; a look-carried screen engages from its authored frame, which the
/// authority reads since a pose is presentation.</summary>
/// <param name="Shape">The name of the ungrouped box in the anchor's creation that shows the picture.</param>
/// <param name="Look">The look row whose wearer carries the picture; a creation look. <see langword="null"/> for a
/// placement-carried screen. Omitted from the wire when null.</param>
/// <param name="Pose">The look's <see cref="WorldLookMotion.Poses"/> frame that holds while the body carries it, or
/// <see langword="null"/> for a box the look always carries; authored only with <see cref="Look"/>. Omitted from the
/// wire when null.</param>
/// <param name="Placements">The attached placement rows that carry the picture, in order of precedence, or
/// <see langword="null"/> for a look-carried screen. Omitted from the wire when null.</param>
/// <param name="Camera">The name of a <see cref="WorldDefinition.Cameras"/> row whose rig frames the body holding the
/// device, or <see langword="null"/> for none (a seat engaged on the carried screen then starts on the framed picture, as
/// at any device). The rig runs against an anchor at the picture's front face whose axes are the picture's: +X its
/// right, +Y its up and +Z its normal, toward the body looking at it (<c>offset</c> and <c>lookAt</c> without
/// <c>worldAxes</c> read in those axes).</param>
/// <param name="Face">Which of the box's faces shows the picture: its front (<c>-Z</c>, a held device's glass, which the
/// body holding it looks at) or its back (<c>+Z</c>, a worn device's glass, which faces out of the body that wears
/// it). Omitted from the wire at its default, <see cref="WorldScreenCarryFace.Front"/>.</param>
public sealed record WorldScreenCarry(
    [property: DocumentText("a creation shape")] string Shape,
    [property: DocumentText("a look in the composed world")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Look = null,
    [property: DocumentText("a creation frame")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Pose = null,
    [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Placements = null,
    [property: DocumentName(WorldNameKind.Camera, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Camera = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] WorldScreenCarryFace Face = WorldScreenCarryFace.Front
) {
    /// <summary>Gets whether attached placements carry the picture rather than a body's look.</summary>
    [JsonIgnore]
    public bool RidesPlacement => (Placements is { Count: > 0 });

    /// <summary>Returns whether any screen's carry lists a placement row.</summary>
    /// <param name="screens">The screen rows.</param>
    /// <param name="placementId">The placement's id.</param>
    /// <returns><see langword="true"/> when a screen's picture can ride the row.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="screens"/> or <paramref name="placementId"/> is
    /// <see langword="null"/>.</exception>
    public static bool Lists(IReadOnlyList<WorldScreen> screens, string placementId) {
        ArgumentNullException.ThrowIfNull(argument: screens);
        ArgumentNullException.ThrowIfNull(argument: placementId);

        for (var row = 0; (row < screens.Count); row++) {
            if ((screens[row].Carry?.Placements is { } placements) && placements.Contains(value: placementId, comparer: StringComparer.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns the slot of the box that shows the picture among a creation's shapes: the first shape named
    /// <see cref="Shape"/>. The presentation and the authority both find the box here, so they agree on whether a
    /// creation carries the picture.</summary>
    /// <param name="shapes">The creation's shapes.</param>
    /// <returns>The shape's slot, or <see langword="null"/> when the creation has no shape by that name.</returns>
    public int? ShapeSlotIn(IReadOnlyList<Puck.World.Authoring.ShapeDocument>? shapes) {
        if (shapes is null) {
            return null;
        }

        for (var slot = 0; (slot < shapes.Count); slot++) {
            if (string.Equals(a: shapes[slot].Name?.Value, b: Shape, comparisonType: StringComparison.Ordinal)) {
                return slot;
            }
        }

        return null;
    }
}
/// <summary>Which face of a carried screen's box shows its picture (<see cref="WorldScreenCarry.Face"/>).</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldScreenCarryFace>))]
public enum WorldScreenCarryFace : byte {
    /// <summary>The box's <c>-Z</c> face, which a body holding the device looks at.</summary>
    Front,
    /// <summary>The box's <c>+Z</c> face, which faces out of a body wearing the device.</summary>
    Back,
}
/// <summary>One diegetic screen in the world — a screen slab emitted by
/// <see cref="Puck.SignedDistance.SdfProgramBuilder"/> whose lit face
/// samples a bound source (or shades as dark glass when unbound). The frame (<see cref="Origin"/>/<see cref="Right"/>/
/// <see cref="Up"/> + <see cref="HalfWidth"/>/<see cref="HalfHeight"/>) is the sampled surface frame and must match the
/// slab's placement; the frame source bakes the geometry translate from it.</summary>
/// <param name="Index">The screen's identity (0..<see cref="Puck.SignedDistance.SdfProgramBuilder.MaxScreenIdentities"/>−1),
/// unique in the world, which this slab declares — the key the source/light providers bind under. A world declares any
/// number of screens; a presentation holds a slot only for those resident at once.</param>
/// <param name="Origin">The front face's world-space center (the sampled surface origin); the geometry center sits one
/// <see cref="HalfDepth"/> behind it along the face normal.</param>
/// <param name="Right">The unit world axis the sampled U increases along (the slab's local +X in world space). Must be
/// orthogonal to <paramref name="Up"/>: the client derives the slab's orientation and UV frame from the pair while the
/// server's collider projects the half-extents onto it, so a skewed pair would render and collide as different
/// solids.</param>
/// <param name="Up">The unit world axis the sampled V increases against — V = 0 at the top (the slab's local +Y in
/// world space).</param>
/// <param name="HalfWidth">The face half-width (the slab's local X half-extent).</param>
/// <param name="HalfHeight">The face half-height (the slab's local Y half-extent).</param>
/// <param name="HalfDepth">The slab's local Z half-extent (its thickness behind the face).</param>
/// <param name="Round">The corner-rounding radius.</param>
/// <param name="Source">The signal the lit face carries.</param>
/// <param name="Route">The engage-route policy.</param>
/// <param name="Solid">The screen slab's solidity facet (a box collider derived from the slab's oriented frame +
/// <c>Margin</c> by <c>Server.WorldColliderSet</c>), or <see langword="null"/> for a decorative screen. Omitted from the
/// wire when null.</param>
/// <param name="Magazine">The per-screen source magazine (the cycle primitive), or <see langword="null"/> for a screen
/// with no magazine — nothing to cycle. Omitted from the wire when null — the whole-row <c>UpsertScreen</c>
/// carries it for free, so no new mutation kind is needed.</param>
/// <param name="Filter">How the face samples its source's image: <c>Nearest</c>, the default, keeps each source pixel
/// crisp, as an emulator or a pixel-art source wants; <c>Linear</c> blends between source pixels, as a camera or a
/// desktop capture wants. The screen's mapping carries it, and a hit maps to the same source pixel under either. Omitted
/// from the wire when <c>Nearest</c>.</param>
/// <param name="Luminance">The display's peak luminance, in nits: a white picture shows at it, and the light the
/// picture casts into the room scales with it. A CRT television shows about 100 to 200, a handheld's unlit panel far
/// less, a desktop monitor about 250. In <c>(0, SdfScreenEmission.MaxLuminance]</c>; absent is
/// <c>SdfScreenEmission.DefaultLuminance</c>. A screen whose source is a window onto another world shows that world's
/// own luminance whatever this says.</param>
/// <param name="Carry">The body that carries the screen's picture while it holds the device (see
/// <see cref="WorldScreenCarry"/>), or <see langword="null"/> for a screen that stays where it is authored. A
/// placement-carried screen's frame here is where its surface rests while nobody holds it; it draws no slab there.
/// Omitted from the wire when null.</param>
/// <param name="Parent">The placement whose coordinates the screen occupies.</param>
/// <param name="PresentationFrame">The placement whose presentation includes this row, independent of its coordinates.</param>
/// <param name="Material">The id of the screen material (<see cref="WorldScreenMaterial"/>, the document's
/// <c>screenMaterials</c>) the face draws its picture through, or <see langword="null"/> for none: the picture as its
/// source made it, filling the face. Refused on a window, which is an opening rather than a display. Omitted from the wire
/// when null.</param>
/// <param name="Adaptation">The share, in [0, 1], of the viewing eye's adaptation the display's picture follows: zero
/// shows a white picture at <paramref name="Luminance"/> under every exposure, so a dark scene's exposure blows it out as
/// a camera does; one shows it at display white whatever the exposure, so the display reads the same by day and by
/// night. The light the picture casts follows the same share, so it keeps its proportion to the picture. Absent is zero.
/// A screen whose source is a window onto another world ignores it. Omitted from the wire when null.</param>
/// <param name="Name">The screen's stable name, unique among the document's screens (<see cref="IsName"/>), or
/// <see langword="null"/> for an unnamed screen. A grant names a screen by it (<c>screen:&lt;name&gt;</c>), which holds
/// whatever <see cref="Index"/> a composition gives the screen, so a module that declares screens can hand its
/// importers the subjects their visitors need. Omitted from the wire when null.</param>
public sealed record WorldScreen(
    int Index,
    [property: DocumentUnit("m")] DocumentVector3 Origin,
    DocumentVector3 Right,
    DocumentVector3 Up,
    [property: DocumentUnit("m")] float HalfWidth,
    [property: DocumentUnit("m")] float HalfHeight,
    [property: DocumentUnit("m")] float HalfDepth,
    [property: DocumentUnit("m")] float Round,
    WorldScreenSource Source,
    WorldScreenRoute Route,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldSolid? Solid = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldScreenMagazine? Magazine = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] GpuSamplerFilter Filter = GpuSamplerFilter.Nearest,
    [property: DocumentUnit("nit")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Luminance = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldScreenCarry? Carry = null,
    [property: DocumentName(WorldNameKind.ScreenMaterial, WorldNameRole.Names, WorldExportFacet.Binding)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Material = null,
    [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PresentationFrame = null,
    [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Parent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Adaptation = null,
    [property: DocumentName(WorldNameKind.Screen, WorldNameRole.Declares)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null
) {
    /// <summary>Determines whether a text is a legal screen name: not blank, free of whitespace and of the
    /// <c>:</c> a subject token separates on, and not a non-negative integer, which a <c>screen:</c> subject reads as an
    /// index.</summary>
    /// <param name="text">The candidate name.</param>
    /// <returns><see langword="true"/> when <paramref name="text"/> can name a screen.</returns>
    public static bool IsName(ReadOnlySpan<char> text) {
        if (text.IsEmpty) { return false; }
        var digits = true;
        foreach (var character in text) {
            if (char.IsWhiteSpace(c: character) || (character == ':')) { return false; }
            digits &= char.IsAsciiDigit(c: character);
        }
        return !digits;
    }
    /// <summary>Returns the screen a list declares at an index.</summary>
    /// <param name="screens">The declared screens.</param>
    /// <param name="index">The screen's index; a negative index names none.</param>
    /// <returns>The screen, or <see langword="null"/> when the list declares none at that index.</returns>
    public static WorldScreen? Find(IReadOnlyList<WorldScreen> screens, int index) {
        if (index < 0) { return null; }
        for (var position = 0; (position < screens.Count); position++) {
            if (screens[position].Index == index) { return screens[position]; }
        }
        return null;
    }
    /// <summary>Returns the screen a list declares under a name (<see cref="Name"/>, compared ordinally); a null row,
    /// which an unvalidated document can hold, names none.</summary>
    /// <param name="screens">The declared screens.</param>
    /// <param name="name">The screen's name.</param>
    /// <returns>The first screen carrying the name, or <see langword="null"/> when none does.</returns>
    public static WorldScreen? Find(IReadOnlyList<WorldScreen?> screens, string name) {
        for (var position = 0; (position < screens.Count); position++) {
            if (string.Equals(a: screens[position]?.Name, b: name, comparisonType: StringComparison.Ordinal)) { return screens[position]; }
        }
        return null;
    }
    /// <summary>Gets the authored slab from a resolved screen in a placement frame.</summary>
    [JsonIgnore] public WorldScreen? Local { get; private init; }

    /// <summary>Resolves the screen into its parent placement while retaining its local slab for drawing.</summary>
    public WorldScreen Placed(IReadOnlyDictionary<string, CompiledPlacementFrame> frames) {
        var screen = Local ?? this;
        if (screen.Parent is not { } parent || !frames.TryGetValue(parent, out var frame)) { return screen; }
        return screen with {
            Local = screen, Origin = frame.ToWorld(Puck.Maths.FixedVector3.FromVector3(screen.Origin)).ToVector3(),
            Right = frame.FixedRotation.Rotate(Puck.Maths.FixedVector3.FromVector3(screen.Right)).ToVector3(), Up = frame.FixedRotation.Rotate(Puck.Maths.FixedVector3.FromVector3(screen.Up)).ToVector3(),
            HalfWidth = screen.HalfWidth * frame.Scale, HalfHeight = screen.HalfHeight * frame.Scale,
            HalfDepth = screen.HalfDepth * frame.Scale, Round = screen.Round * frame.Scale,
        };
    }

    /// <summary>Returns the unit normal of the screen's face in fixed point, pointing to the side the picture faces:
    /// <see cref="Right"/> crossed with <see cref="Up"/>, the side the drawn slab's front stands toward. A simulation
    /// decision that asks which side of the screen a body stands on reads this, so every machine answers alike.</summary>
    /// <returns>The normal.</returns>
    public Puck.Maths.FixedVector3 FixedFacing() => Puck.Maths.FixedVector3.Cross(
        left: Puck.Maths.FixedVector3.FromVector3(value: Right),
        right: Puck.Maths.FixedVector3.FromVector3(value: Up)
    ).Normalize();
}
/// <summary>
/// An authored screen material: how a display's face draws its picture through the screen shading's display treatment,
/// a row of the document's <c>screenMaterials</c> that screens and creation faces name by <see cref="Id"/>. The
/// treatment models a display's own pixel structure over the picture, which always fills the face: a darkening between
/// source rows, coloured stripes across each source column, a radial vignette, a glint at grazing angles, and the face's
/// rounded, softened edge. Every term is the author's (the standard package authors a cathode-ray tube,
/// <c>worlds/standard/skin.puck</c>); zero turns a term off, and a view's screen fidelity fades the whole treatment out
/// as a seat frames the screen. Presentation only: a material never moves the mapping a pointer hit takes.
/// </summary>
/// <param name="Id">The id screens and faces name the material by; unique among the document's materials.</param>
/// <param name="Scanlines">How dark the gap between source rows draws, in [0, 1]: one source row a cosine period.</param>
/// <param name="SubpixelStripes">How strong the red, green and blue stripes across each source column draw, in [0, 1].</param>
/// <param name="Vignette">How much the face darkens toward its corners, in [0, 1].</param>
/// <param name="Glint">How bright the glass's rim glint at grazing view angles adds, in [0, 1].</param>
/// <param name="GlintPower">How tightly the glint hugs grazing angles: the exponent of one minus the view cosine, positive.</param>
/// <param name="CornerRadius">The face's corner rounding, as a fraction of the face, in [0, 0.5).</param>
/// <param name="EdgeSoftness">The width over which the face's edge fades to black, as a fraction of the face, in [0, 0.5).</param>
public sealed record WorldScreenMaterial(
    [property: DocumentName(WorldNameKind.ScreenMaterial, WorldNameRole.Declares)] string Id,
    float Scanlines = 0f,
    float SubpixelStripes = 0f,
    float Vignette = 0f,
    float Glint = 0f,
    float GlintPower = 1f,
    float CornerRadius = 0f,
    float EdgeSoftness = 0f
) {
    /// <summary>Returns the material a screen or face names among a document's materials.</summary>
    /// <param name="materials">The document's materials.</param>
    /// <param name="id">The material's id, or <see langword="null"/> for none.</param>
    /// <returns>The named material, or <see langword="null"/> when <paramref name="id"/> is null or names none.</returns>
    public static WorldScreenMaterial? Find(IReadOnlyList<WorldScreenMaterial> materials, string? id) {
        ArgumentNullException.ThrowIfNull(argument: materials);

        if (id is null) {
            return null;
        }

        for (var index = 0; index < materials.Count; index++) {
            var material = materials[index];
            if (string.Equals(a: material?.Id, b: id, comparisonType: StringComparison.Ordinal)) {
                return material;
            }
        }

        return null;
    }
}
/// <summary>An opening's refraction and contact rings (<c>screens[].source.ripple</c>): idle interfering waves,
/// expanding rings when a body touches or crosses the glass, an edge fade and a caustic highlight. Every member is
/// optional and neutral (zero displacement, zero glow, unit contact strengths, exact collider contact) when omitted.
/// Presentation only.</summary>
/// <param name="IdleAmplitude">Metres of image displacement the idle waves add at most; zero leaves the glass still until touched.</param>
/// <param name="ContactAmplitude">Metres of image displacement a fresh contact's ring reaches; zero disables contact rings.</param>
/// <param name="Speed">Metres per second a contact ring's front travels.</param>
/// <param name="RingLength">Metres between a contact ring's crests.</param>
/// <param name="Lifetime">Seconds a contact's rings last.</param>
/// <param name="Edge">Share of the glass at each edge over which the refraction fades out, in [0, 0.5].</param>
/// <param name="Glow">Brightness of the caustic highlight riding the waves and rings.</param>
/// <param name="GlowColor">Linear RGB colour of the caustic highlight; absent is white [1, 1, 1].</param>
/// <param name="TouchStrength">Strength of a contact made by touching the glass, in [0, 1]; absent is 1.</param>
/// <param name="CrossStrength">Strength of a contact made by passing through the glass, in [0, 1]; absent is 1.</param>
/// <param name="Reach">Extra distance, in metres past a body's collider radius, within which the body touches the glass; absent is 0.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldOpeningRipple(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float IdleAmplitude = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float ContactAmplitude = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Speed = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float RingLength = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Lifetime = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Edge = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Glow = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentVector3? GlowColor = null,
    float TouchStrength = 1f,
    float CrossStrength = 1f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Reach = 0f
);
