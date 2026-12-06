using Puck.Abstractions.Documents;

namespace Puck.World;

/// <summary>A view's durable render quality. A name of <c>*</c> supplies the defaults for the world's own player views
/// (<c>world</c>, <c>world$2</c> on); a named row overrides only that view, and a camera or session view takes only a row
/// that names it, rendering native otherwise. Pins are session state and have no document member.</summary>
/// <param name="Name">The render view's instance name, or <c>*</c> for the player-view defaults.</param>
/// <param name="RenderScale">The scalar allocation ceiling, or null to inherit the render defaults.</param>
/// <param name="RenderScaleFloor">The lowest dynamic grid tier, or null to use the selected tier's floor (Quarter by default).</param>
/// <param name="Tier">The authored quality preset whose floor this view uses.</param>
public sealed record WorldViewQuality(
    [property: DocumentText("a render view instance name or the default selector *")] string Name,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float? RenderScale = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldRenderScaleTier? RenderScaleFloor = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Puck.Abstractions.Presentation.QualityTier? Tier = null
);
/// <summary>One slot of a <see cref="WorldViewLayout"/> — a normalized rect (origin top-left, Y down) plus what fills it.
/// A slot whose <see cref="Camera"/> and <see cref="Instance"/> are both <see langword="null"/> shows the seat that owns
/// this slot (the next joined seat in slot order); a named camera renders that authored view into the rect; a named graph
/// instance (a <see cref="WorldViewGraph"/> row) shows its selected image output in the rect, placed over the SDF world by
/// the render graph's root — a slot names at most one of the two (the validator refuses both authored together).</summary>
/// <param name="X">The rect's left edge, normalized [0, 1]. Default 0.</param>
/// <param name="Y">The rect's top edge, normalized [0, 1]. Default 0.</param>
/// <param name="Width">The rect's width, normalized (0, 1]. Default 1, so a slot that authors no rect fills the
/// window.</param>
/// <param name="Height">The rect's height, normalized (0, 1]. Default 1.</param>
/// <param name="Camera">The authored camera name filling this slot, or <see langword="null"/> for the seat that owns it
/// (or the instance named by <see cref="Instance"/>).</param>
/// <param name="Instance">The <c>views.graphs</c> row name whose output fills this slot, or <see langword="null"/> for
/// a seat or camera slot.</param>
[method: System.Text.Json.Serialization.JsonConstructor]
public readonly record struct WorldViewSlot(
    float X = 0f,
    float Y = 0f,
    float Width = 1f,
    float Height = 1f,
    [property: DocumentName(WorldNameKind.Camera, WorldNameRole.Names)] string? Camera = null,
    [property: DocumentText("a view instance name")]
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Instance = null
) {
    /// <summary>Creates a full-window slot, matching an authored slot with omitted rectangle fields.</summary>
    public WorldViewSlot() : this(X: 0f, Y: 0f, Width: 1f, Height: 1f, Camera: null, Instance: null) { }
}
/// <summary>How often a <see cref="WorldViewGraph"/> instance refreshes: exactly one of <see cref="Divisor"/> and
/// <see cref="Hertz"/>. Presentation only; nothing here reaches simulation state.</summary>
/// <param name="Divisor">The instance renders at most once every this many presented frames, or <see langword="null"/>
/// when <see cref="Hertz"/> states the rate.</param>
/// <param name="Hertz">The most renders a second, or <see langword="null"/> when <see cref="Divisor"/> states the
/// rate.</param>
public sealed record WorldViewGraphRefresh(
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? Divisor = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? Hertz = null);
/// <summary>One external version of a graph instance's document bound to another instance's output.</summary>
/// <param name="Resource">The external version of the instance's graph document the binding fills.</param>
/// <param name="Instance">The <c>views.graphs</c> row whose output fills it. Naming the row's own instance reads its
/// previous frame.</param>
/// <param name="PreviousFrame">Whether the read takes the producer's previous completed frame, which lets two instances
/// show each other. Default <see langword="false"/>: the producer renders first in the same frame.</param>
public sealed record WorldViewGraphInput(
    [property: DocumentText("a render graph resource")] string Resource,
    [property: DocumentText("a view instance name")] string Instance,
    bool PreviousFrame = false
);
/// <summary>One named instance of a frame graph: a view rendered by a <c>puck.render.graph.v1</c> document, such as a
/// pane, a game camera shown on a screen, or a nested world, or an engine package's producer such as the SDF world. A
/// <see cref="WorldViewSlot.Instance"/> shows it in a layout, and the <c>pipeline.*</c> console verbs address it by
/// name. The row carries authored intent; planning, scheduling, compilation and resources belong to the
/// renderer.</summary>
/// <param name="Name">The instance's stable name (a <c>SafeName</c>, unique within the section), which another row's
/// input, a layout slot and a capture name.</param>
/// <param name="Source">Where the instance's graph comes from, or <see langword="null"/> for a row that names a
/// <see cref="Package"/>: a <c>puck.render.graph.v1</c> graph document, a one-off shader source file, which reads as a
/// one-pass graph, or a <c>puck.shader.package.v1</c> package directory, which loads with its source tree gone. It
/// resolves beside the document that authors it (<see cref="WorldDocumentPaths"/>), like every relative path a
/// document authors.</param>
/// <param name="Package">The engine package whose producer renders the instance, such as <c>sdf.world</c>, or an
/// uploaded producer's source package, <c>source.&lt;producer id&gt;</c>, opened from <see cref="Settings"/> and converted
/// once a frame at most however many instances read it, or <see langword="null"/> for a row that names a
/// <see cref="Source"/>. A package instance reads no input and takes no time scale, output or override.</param>
/// <param name="Refresh">How often it refreshes, or <see langword="null"/> for every frame something visible reads
/// it.</param>
/// <param name="Inputs">The external versions of its graph bound to other instances' outputs, or
/// <see langword="null"/> for none.</param>
/// <param name="TimeScale">The instance clock's rate multiplier — presentation only, never simulation state. Default 1;
/// 0 freezes the clock.</param>
/// <param name="Output">The image version the instance shows, or <see langword="null"/> for the source's first
/// declared output.</param>
/// <param name="Overrides">This instance's parameter overrides, keyed by pass name; each value is that pass's config
/// object keyed by field. A field absent here keeps the default the shared source declares, so two instances of one
/// source differ only in what they override. The source's config schema binds them when a boot, a
/// <c>world.load</c> or <c>world.reload</c>, a commit, or an upsert names them (the server reads the source, and
/// refuses a value by name), and again when a graph installs (the host binds them into its passes).
/// <see langword="null"/> overrides nothing.</param>
/// <param name="Parameters">This instance's bound parameters, keyed by pass name and then by config field: a number,
/// or a <c>state.&lt;row&gt;[.&lt;key&gt;][.$target]</c> token naming a Fixed or Int cell whose value the pass reads
/// through its state mirror slot, eased by default. A field a row names both here and in <see cref="Overrides"/> is
/// refused by name, and a binding that does not resolve leaves the field at its source's default.
/// <see langword="null"/> binds nothing.</param>
/// <param name="Tier">The quality tier the instance renders at, from the authored quality vocabulary: the variant of
/// its source's package it loads, or the tier its source compiles for where no package holds it. A tier selects how
/// the passes compute and never what they read, so two documents differing only in a row's tier present the same
/// state. <see langword="null"/> loads the variant no tier names.</param>
/// <param name="Settings">A source package row's producer settings, which its producer opens the image with and its
/// shape validates, as a screen's <c>producer</c> source's settings are, or <see langword="null"/> for the producer's
/// defaults. Only a row naming a source package (<c>source.&lt;producer id&gt;</c>) takes settings.</param>
/// <param name="Fit">How a layout slot showing the instance fits its image:
/// <see cref="Puck.Commands.SourceFit.Stretch"/> fills the slot whatever the two aspect ratios, and
/// <see cref="Puck.Commands.SourceFit.Contain"/> shows the whole image at its own aspect ratio, centred, with letterbox
/// bars where it does not reach the slot's edges, which a pointer passes through to the game. A window capture's aspect
/// ratio is the captured window's, whatever its profile extent. A pane is never cropped, so
/// <see cref="Puck.Commands.SourceFit.Cover"/> is refused. <see langword="null"/> stretches.</param>
public sealed record WorldViewGraph(
    [property: DocumentText("a view graph instance name")] string Name,
    [property: DocumentText("a view graph's source is a document path")]
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Source = null,
    [property: DocumentText("a shader package name")]
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Package = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldViewGraphRefresh? Refresh = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldViewGraphInput>? Inputs = null,
    float TimeScale = 1f,
    [property: DocumentText("a render graph resource")]
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Output = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, System.Text.Json.JsonElement>? Overrides = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, System.Text.Json.JsonElement>? Settings = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, IReadOnlyDictionary<string, BindableScalar>>? Parameters = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Puck.Abstractions.Presentation.QualityTier? Tier = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Puck.Commands.SourceFit? Fit = null
);
/// <summary>One pass the render graph composition synthesizes runs over the composed frame: a post-process package pass
/// of the root graph (<c>WorldViewGraphs.MainInstance</c>), written as a <c>puck.render.graph.v1</c> document's
/// <c>packages</c> row is, less its ports. The rows run in order after every view and pane is placed and before the
/// overlay, each reading the frame the pass before it wrote and writing the frame the next reads, so a row names no
/// input or output. Presentation only; nothing here reaches simulation state.</summary>
/// <param name="Name">The pass's name in the root graph (a <c>SafeName</c>, unique within the section and distinct from
/// every <c>views.graphs</c> row, whose place pass the root names after the row), which a probe parameter's
/// <c>post</c> target names.</param>
/// <param name="Package">The post-process package the pass runs, a render graph package id such as
/// <c>sdf.film-grain</c>, checked against the host's catalog at document load.</param>
/// <param name="Config">The package's config values, each absent field at its default, or <see langword="null"/> for
/// every default. The graph compiler binds them against the package's schema when the root graph is composed, and a
/// boot refuses a value that does not bind, naming the row.</param>
public sealed record WorldViewPostPass(
    [property: DocumentText("a post pass name")] string Name,
    [property: DocumentText("a shader package name")] string Package,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] System.Text.Json.JsonElement? Config = null
);
/// <summary>The presentation's price ceilings: the pass-pixels the graph scheduler holds the instances the display does
/// not show directly to, and the bytes the <c>views.graphs</c> rows' bound parameters may owe their passes
/// (<see cref="WorldBindingCost"/>).</summary>
/// <param name="PassPixelsPerFrame">The pass-pixels (passes times rendered pixels) those instances may spend in one
/// presented frame; the stalest due instance is admitted first and the rest read their latest completed output. 0 sets
/// no ceiling.</param>
/// <param name="BytesPerTick">The bytes every bound parameter together may owe its pass on a tick that moves its row,
/// or 0 for no ceiling. A document whose bindings exceed it is refused, naming the graph and the binding that crosses
/// it.</param>
/// <param name="BytesPerFrame">The bytes every bound parameter together may owe its pass on each presented frame
/// between ticks, or 0 for no ceiling, refused the same way.</param>
public sealed record WorldViewGraphBudget(long PassPixelsPerFrame = 0, long BytesPerTick = 0, long BytesPerFrame = 0);
/// <summary>One named window composition — an ordered list of <see cref="WorldViewSlot"/>s plus a transition envelope,
/// selected for a given session shape by its <see cref="SeatCount"/> (0 = the catch-all for any joined-seat count). The
/// data-side replacement for a compiled layout <c>switch</c>: an author can see it, change it, and add arrangements.</summary>
/// <param name="Name">The layout's stable name (the <c>view.override layout</c> override handle; unique within the section).</param>
/// <param name="Slots">The slots, in order (a null-camera slot binds the next joined seat).</param>
/// <param name="SeatCount">The joined-seat count this layout composes for, or 0 for the catch-all. Default 0.</param>
/// <param name="Transition">The ease into this composition when it becomes active: how long it takes and how far the
/// render scale dips while it runs. Absent is the neutral <see cref="WorldViewTransition"/>, a cut with no dip.</param>
public sealed record WorldViewLayout(
    [property: DocumentText("a view layout name")] string Name,
    IReadOnlyList<WorldViewSlot> Slots,
    int SeatCount = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldViewTransition? Transition = null
) {
    private readonly IReadOnlyList<WorldViewSlot> m_slots = (Slots ?? []);

    /// <summary>Gets the slots, in order. The absence-coalesce lives in the accessor for the same reason
    /// <see cref="WorldHudPanel.Elements"/>'s does.</summary>
    public IReadOnlyList<WorldViewSlot> Slots {
        get => m_slots;
        init => m_slots = (value ?? []);
    }
}
/// <summary>The transition envelope of a composition change: how long the ease takes and how far the render scale dips
/// while it runs. A layout carries one as <see cref="WorldViewLayout.Transition"/> and the built-in seat ladder as
/// <see cref="WorldViewDefaults.BuiltinTransition"/>; the defaults are neutral, a cut with no dip.</summary>
/// <param name="Seconds">How long the ease takes, in seconds; 0 is a cut. Default 0.</param>
/// <param name="RenderScale">The render scale (0, 1] applied to every slot mid-transition; 1 is no dip. Default 1.</param>
public sealed record WorldViewTransition([property: DocumentUnit("s")] float Seconds = 0f, [property: DocumentUnit("%")] float RenderScale = 1f) {
    /// <summary>Gets the neutral envelope, a cut with no dip, which an absent transition reads as.</summary>
    public static WorldViewTransition Cut { get; } = new();
}
/// <summary>The <c>views</c> document section — the seat framing every seat wakes on plus the authored named layouts. A
/// REQUIRED section every document carries; an empty layout list falls the composer through to the built-in seat
/// ladder.</summary>
/// <summary>The authored structure of live seat-camera control.</summary>
/// <param name="YawReference">What the camera yaw is relative to.</param>
/// <param name="MinPitch">The minimum live pitch offset in radians.</param>
/// <param name="MaxPitch">The maximum live pitch offset in radians.</param>
/// <param name="Follow">The follow camera: with no look input the camera yaw eases in behind the body's heading;
/// any look input (a deflected look stick, a held orbit/steer) is free-look and the follow yields for as long as
/// it lasts. Optional; absent is a still camera that goes only where look input sends it. Needs
/// <see cref="WorldSeatYawReference.World"/> — a body-relative yaw already rides the body.</param>
/// <param name="AutoFirstPerson">The automatic pull-in policy; absent, automatic pull-in is unavailable whatever a
/// player or session asks.</param>
/// <param name="Boom">Optional authored distance limits and input step for the interactive orbit.</param>
/// <param name="FaceFrame">The frame the seat's movement resolves in while its body holds a face it cannot stand
/// on.</param>
/// <param name="HeadingFrame">A literal or <c>state.&lt;row&gt;[.&lt;key&gt;]</c> binding (a <c>$body</c> key reads the
/// seat's body) that, while it reads nonzero, resolves the seat's movement in its body's heading and lets no travel turn
/// that heading, as a held face under <see cref="WorldSeatFaceFrame.Body"/> does: a body the rules keep facing a locked
/// target then strafes round it whichever way the camera looks. <see langword="null"/> never does.</param>
/// <param name="Jump">What a third-person look does when its body jumps: a pose or teleport, or an arrival under a new
/// authority (a door, a seam or a spawn in another world). Default <see cref="WorldSeatJump.Keep"/>.</param>
public sealed record WorldSeatViewControl(WorldSeatYawReference YawReference, float MinPitch, float MaxPitch,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldSeatFollow? Follow = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldCameraAutoFirstPerson? AutoFirstPerson = null,
    WorldCameraBoom? Boom = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] WorldSeatFaceFrame FaceFrame = WorldSeatFaceFrame.Camera,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] BindableScalar? HeadingFrame = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] WorldSeatJump Jump = WorldSeatJump.Keep);
/// <summary>What a seat's third-person look does when the body it frames jumps: is posed or teleported, or arrives under
/// a new authority. A first-person look always takes the body's new facing, since it is the facing.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(Puck.Abstractions.Documents.StrictEnumConverter<WorldSeatJump>))]
public enum WorldSeatJump : byte {
    /// <summary>The camera keeps its place around the body: the look and the eased boom turn by the turn the body was
    /// seen to take, so a body carried through a turned door is seen as the door's window showed it.</summary>
    Keep,
    /// <summary>The camera cuts to behind the body's new heading, keeping its pitch and distance.</summary>
    Recenter,
}
/// <summary>The frame a seat's camera-framed movement resolves in while its body holds a face it cannot stand on (the
/// <c>HoldingUnwalkable</c> body fact).</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(Puck.Abstractions.Documents.StrictEnumConverter<WorldSeatFaceFrame>))]
public enum WorldSeatFaceFrame : byte {
    /// <summary>The camera's yaw, as on the ground: the direction pushed on screen is laid onto the face, so orbiting
    /// the camera changes which push climbs.</summary>
    Camera,
    /// <summary>The body's own heading: forward, back and sideways stay the body's on the face wherever the camera
    /// orbits. Under a hold row that faces its body into the face, forward climbs and sideways traverses.</summary>
    Body,
}
/// <summary>Authored bounds for a seat's interactive orbit distance, in full-size metres.</summary>
/// <param name="Minimum">The closest requested orbit distance.</param>
/// <param name="Maximum">The farthest requested orbit distance.</param>
/// <param name="Step">Distance removed by one positive input unit.</param>
public sealed record WorldCameraBoom(float Minimum, float Maximum, float Step);
/// <summary>Opt-in automatic first person. Distances are full-size metres; dwell requires consecutive time
/// below entry or above exit clearance. The gap retains the current view.</summary>
/// <param name="Enabled">Whether automatic pull-in is the author's default.</param>
/// <param name="EntryDistance">Maximum constrained room for entry.</param>
/// <param name="EntrySeconds">Continuous constrained time before entry.</param>
/// <param name="ExitDistance">Minimum open room for exit, greater than entry.</param>
/// <param name="ExitSeconds">Continuous clear time before exit.</param>
public sealed record WorldCameraAutoFirstPerson(bool Enabled, float EntryDistance, float EntrySeconds, float ExitDistance,
    float ExitSeconds);
/// <summary>The follow camera's shape.</summary>
/// <param name="Rate">The exponential rate (per second) the camera yaw closes on the heading — about 63% of the
/// remaining angle per <c>1/rate</c> seconds; larger is a stiffer follow.</param>
/// <param name="WhileIdle">Whether the follow also runs while the body has no movement input. <see langword="false"/>
/// (the default) is the classic feel: after a free-look the camera stays where you left it until you move.</param>
public sealed record WorldSeatFollow(float Rate, bool WhileIdle = false);
/// <summary>What a seat camera's yaw is relative to.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(Puck.Abstractions.Documents.StrictEnumConverter<WorldSeatYawReference>))]
public enum WorldSeatYawReference : byte {
    World,
    Body,
}
/// <summary>
/// One row of <c>views.framings</c>: a framing a seat's camera eases to, in place of its chase framing, while a
/// condition holds, such as a seat at a bench, an instrument or a desk. Each frame a seat holds the first row, in
/// document order, whose <paramref name="When"/> reads positive for it; its camera eases onto
/// <paramref name="Program"/>, resolved against the seat's own body pose, and back once no row holds. The ease is timed
/// by the program's own <c>dynamics</c> op, or by the seat rig's where it authors none. Presentation only: the rules
/// that seat a player and the state they write stay the document's.
/// </summary>
/// <param name="Id">The row's stable id, unique within the section; the camera read-back names the held row by it.</param>
/// <param name="Program">The camera program the seat's camera eases to: a name in the document's program table
/// (<c>views.programs</c>, a <c>cameras[].rig</c>). Its <c>anchor</c>'s <c>reference</c> subject is the seat's body, and
/// a binding keyed <c>$body</c> in any of its operands reads the seat's body, as the row's condition does.</param>
/// <param name="When">The row holds while this is positive. A binding keyed <c>$body</c> reads the cell of the seat's
/// own body, so the row frames only the seats that satisfy it.</param>
/// <param name="Near">The framing's near-plane distance from its eye, in world units, so nothing nearer draws (a
/// seated avatar between the eye and what it frames); zero keeps the camera's own. Non-negative.</param>
/// <param name="HideRadius">The radius, in world units, about the root of the body the program's <c>anchor</c> names
/// (an <c>entity</c> subject) within which that body fades from the seat's view as the camera's eye nears it: solid
/// from twice the radius out, gone at the radius. A camera that eases onto another body's own eye passes through that
/// body dissolved, never cut open by the near plane. While the camera eases onto the row from beyond three times the
/// radius, its look holds on that body, so the camera flies into it with it in frame and takes up the program's own
/// look as it passes inside. Zero, the default, fades nothing and eases the look straight onto the program's.
/// Non-negative.</param>
/// <param name="Look">Whether the seat's live look turns the row's program, as it turns a camera mode's: its orbits add
/// the look to their angles and a look-at with no subject looks where the seat looks, so a player aims the framing (a
/// first-person view the player runs about in). <see langword="false"/>, the default, holds the program at its authored
/// angles.</param>
/// <param name="CutBack">Whether the seat's camera cuts straight back to its own, with its own look, when the row stops
/// holding: for a framing that ends far from the seat (a tour that finishes across the world), whose ease back would
/// carry the eye along the straight line between them through whatever stands in between. <see langword="false"/>, the
/// default, eases back on the response the row eased in on, keeping the framing's last look.</param>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldSeatFraming(
    [property: DocumentText("a seat framing id")] string Id,
    [property: DocumentText("a camera program name")] string Program,
    BindableScalar When,
    float Near = 0f,
    bool Look = false,
    float HideRadius = 0f,
    bool CutBack = false
);
/// <summary>The <see cref="WorldSeatFraming"/> bounds <c>WorldDefinitionValidator</c> enforces.</summary>
public static class WorldSeatFramingCapacity {
    /// <summary>The most rows <c>views.framings</c> holds: every seat reads each row's condition every frame.</summary>
    public const int MaxRows = 32;
}
/// <summary>A viewport point to sample after the centre during a patrol.</summary>
/// <param name="X">Normalized horizontal coordinate, from the left.</param>
/// <param name="Y">Normalized vertical coordinate, from the top.</param>
public readonly record struct WorldPatrolSample(float X, float Y) {
    /// <summary>The maximum authored point count in addition to the centre.</summary>
    public const int MaxAdditional = 7;
}

/// <param name="Layouts">The authored named layouts (empty = the built-in ladder).</param>
/// <param name="SeatRigRaw">The authored chase framing, or <see langword="null"/> for a document that seats no
/// body; <see cref="SeatRig"/> is what a reader resolves through.</param>
/// <param name="SeatControlRaw">The authored constraints for live seat camera input, or <see langword="null"/>
/// for a document that seats no body; <see cref="SeatControl"/> is what a reader resolves through.</param>
/// <param name="ShaderToolchain">The directory holding the graph compiler's <c>dxc</c>, or <see langword="null"/> to
/// resolve it by bare name through the ordinary executable search path — never an environment variable.</param>
/// <param name="Graphs">The authored <c>views.graphs</c> frame-graph instances (empty = none declared).</param>
/// <param name="Root">The <c>views.graphs</c> row the display shows and captures read, or <see langword="null"/> for
/// the render graph composition synthesizes from the document around <c>WorldViewGraphs.WorldInstance</c> and
/// <c>WorldViewGraphs.MainInstance</c>. A world that names its root authors its whole render graph, the
/// <c>sdf.world</c> package row included.</param>
/// <param name="GraphBudget">The graph scheduler's price ceiling, or <see langword="null"/> for none.</param>
/// <param name="Post">The post-process passes the synthesized root graph runs over the composed frame, in order, before
/// the overlay, or <see langword="null"/> for none. A world that names <see cref="Root"/> authors its whole graph and
/// names none.</param>
/// <param name="NestingDepthRaw">How many screens deep a view of a world shows another world's view, or
/// <see langword="null"/> for <see cref="Puck.Hosting.RenderGraphInstanceSet.DefaultNestingDepth"/>; refused past
/// <see cref="Puck.Hosting.RenderGraphInstanceSet.MaxNestingDepth"/>. <see cref="NestingDepth"/> is what a reader
/// resolves through.</param>
/// <param name="Quality">Per-view render quality and tier floors; a row named * supplies the defaults.</param>
/// <param name="ProgramsRaw">The named camera programs no camera or seat resolves through directly: the framings a
/// <see cref="WorldCameraProgramOp.SelectProgram"/> or <see cref="WorldCameraProgramOp.Blend"/> names, such as the
/// cases a seat rig selects between. <see cref="Programs"/> is what a reader resolves through.</param>
/// <param name="BuiltinTransition">The ease into or out of the built-in seat ladder (the composition no authored
/// layout selects), or <see langword="null"/> for the neutral <see cref="WorldViewTransition"/> defaults (a cut). An authored layout
/// brings its own envelope.</param>
/// <param name="Framings">The framings a seat's camera eases to while their conditions hold
/// (<see cref="WorldSeatFraming"/>), or <see langword="null"/> for none.</param>
/// <param name="PortalLeadRaw">How early the world's portals warm the worlds behind them, in metres of walk, or
/// <see langword="null"/> for <see cref="DefaultPortalLead"/>; <see cref="PortalLead"/> is what a reader resolves
/// through. Finite and non-negative.</param>
/// <param name="PatrolSamples">Additional normalized viewport coordinates for the patrol tool.</param>
/// <param name="DefaultCamera">The named camera in <c>cameras</c> presented when no local seat or session camera frames
/// the world; absent uses the neutral origin camera.</param>
public sealed record WorldViewDefaults(
    IReadOnlyList<WorldViewLayout>? Layouts = null,
    [property: System.Text.Json.Serialization.JsonPropertyName("seatRig"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldCameraProgram? SeatRigRaw = null,
    [property: System.Text.Json.Serialization.JsonPropertyName("seatControl"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldSeatViewControl? SeatControlRaw = null,
    [property: DocumentText("a shader toolchain id")]
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? ShaderToolchain = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldViewGraph>? Graphs = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldViewGraphBudget? GraphBudget = null,
    [property: DocumentText("a view instance name")]
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Root = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldViewPostPass>? Post = null,
    int? NestingDepthRaw = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldViewQuality>? Quality = null,
    [property: System.Text.Json.Serialization.JsonPropertyName("programs"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldCameraProgram>? ProgramsRaw = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldViewTransition? BuiltinTransition = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldSeatFraming>? Framings = null,
    [property: System.Text.Json.Serialization.JsonPropertyName("portalLead"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float? PortalLeadRaw = null,
    IReadOnlyList<WorldPatrolSample>? PatrolSamples = null,
    [property: DocumentName(WorldNameKind.Camera, WorldNameRole.Names)]
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? DefaultCamera = null
) {
    /// <summary>The walk, in metres, within which a portal's glass out of sight keeps the world behind it resident when
    /// a document authors no <c>portalLead</c>: neutral zero warms no out-of-sight portal until authored.</summary>
    public const float DefaultPortalLead = 0f;

    /// <summary>Gets how early this world's portals warm the worlds behind them: a glass out of its viewer's sight keeps
    /// its world resident while the viewer's walk to the glass's facing side, plus the glass's own reach, is no longer
    /// than this many metres. The authored <c>portalLead</c>, or <see cref="DefaultPortalLead"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public float PortalLead => (PortalLeadRaw ?? DefaultPortalLead);

    private readonly IReadOnlyList<WorldViewLayout> m_layouts = (Layouts ?? []);

    /// <summary>Gets the authored limit on nested screens, or null for the default limit.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("nestingDepth"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? NestingDepthRaw { get { WorldDocumentReads.Note(WorldDocumentInput.ViewNesting); return field; } init; } = NestingDepthRaw;

    // Record equality covers every member, including ones added later. This comparison masks only nesting depth.
    internal bool SameConfiguration(WorldViewDefaults other) =>
        Equals(NestingDepthRaw == other.NestingDepthRaw ? other : other with { NestingDepthRaw = NestingDepthRaw });

    /// <summary>Gets the named camera programs the section declares for selects and blends to name, or an empty list
    /// where it authors none.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<WorldCameraProgram> Programs => (ProgramsRaw ?? []);

    /// <summary>Gets how many screens deep the presentation of this world nests: a portal whose face shows another
    /// world renders that world's own screens, its portals included, recursively to this many levels, so two portals
    /// facing each other end here; a face past it draws its session's fallback colour, and a hit through the screens
    /// walks at most this many deep. The authored <c>nestingDepth</c>, or
    /// <see cref="Puck.Hosting.RenderGraphInstanceSet.DefaultNestingDepth"/> where the document authors none. 1 shows
    /// the boot world's portals and nothing through them; 0 shows no portal at all.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int NestingDepth => (NestingDepthRaw ?? Puck.Hosting.RenderGraphInstanceSet.DefaultNestingDepth);
    /// <summary>Gets the placeholder an UNAUTHORED <c>views</c> section resolves to — an empty program, holding the
    /// property non-null between parse and validation. The engine carries no camera policy of its own: a world
    /// AUTHORS its chase framing (the island's <c>seatRig</c>) or inherits it from its basis. A document whose census implies a body is refused for authoring no <c>views</c>
    /// (<c>WorldDefinitionValidator</c>), so nothing ever composes a seat view from this. Control feel is not here
    /// either: it is per-seat, on <see cref="WorldPlayerDefaults.SeatLook"/>.</summary>
    public static WorldViewDefaults Absent { get; } = new(
        SeatRigRaw: new WorldCameraProgram(
            Name: "absent",
            Version: WorldCameraProgram.CurrentVersion,
            Operations: [
                new WorldCameraProgramOp.Orbit(
                    Distance: 0.01f,
                    Yaw: new BindableScalar(literal: 0f),
                    Pitch: new BindableScalar(literal: 0f)
                ),
                new WorldCameraProgramOp.FieldOfView(FieldOfViewRadians: new BindableScalar(literal: 1f)),
            ]
        ),
        SeatControlRaw: new WorldSeatViewControl(
            MaxPitch: 0f,
            MinPitch: 0f,
            YawReference: WorldSeatYawReference.World
        ),
        Layouts: []
    );
    /// <summary>Gets the chase framing every seat's view resolves through by default: the authored rig, or
    /// <see cref="Absent"/>'s where the document authors none.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldCameraProgram SeatRig => (SeatRigRaw ?? Absent.SeatRigRaw!);
    /// <summary>Gets the structural constraints for live seat camera input: the authored control, or
    /// <see cref="Absent"/>'s where the document authors none.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldSeatViewControl SeatControl => (SeatControlRaw ?? Absent.SeatControlRaw!);
    /// <summary>Gets the authored named layouts. The absence-coalesce lives in the accessor for the same reason
    /// <see cref="WorldHudPanel.Elements"/>'s does.</summary>
    public IReadOnlyList<WorldViewLayout> Layouts {
        get => m_layouts;
        init => m_layouts = (value ?? []);
    }
}
