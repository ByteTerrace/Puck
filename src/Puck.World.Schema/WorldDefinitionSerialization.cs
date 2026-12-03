using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Puck.Abstractions.Documents;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Machines;
using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World;

/// <summary>
/// The System.Text.Json source-generation context for the world document (<c>puck.world.definition.v1</c>) — the only
/// sanctioned entry point for (de)serializing a <see cref="WorldDefinition"/>. Source-gen (not runtime reflection) keeps
/// the load/save boundary trimming/AOT-clean; every row type in the document graph rejects an unmapped member by
/// default (<c>UnmappedMemberHandling = Disallow</c> below) — an authoring typo or a stale field fails loud, by name
/// and by row type, rather than vanishing silently. The one carve-out is <see cref="WorldDefinition"/>'s own root:
/// its <see cref="WorldDefinition.Extensions"/> property carries <c>[JsonExtensionData]</c>, which STJ always prefers
/// over the ambient Disallow default — an unmapped top-level member still round-trips into that bag and is judged by
/// <see cref="DocumentExtensionsPolicy"/> instead (a reserved '$'/'_' prefix passes; any
/// other key is a validator rejection). Nothing else in the graph carries that attribute, so every nested row is
/// unconditionally strict. Every enum the document graph carries declares its own strict by-name
/// conversion (writes the exact declared member name, refuses a numeric token on read) at the enum's OWN
/// declaration via <c>[JsonConverter(typeof(StrictEnumConverter&lt;TEnum&gt;))]</c> (<see cref="Puck.Physics.Motion.BodyMotionOp"/>,
/// <see cref="IntentSource"/>, <see cref="WorldContactRequirement"/>, <see cref="Puck.Physics.Motion.ActionFact"/>,
/// <see cref="ExpressionOp"/>, <see cref="ChannelRole"/>, <see cref="ShadowTier"/>,
/// <see cref="WorldRenderScaleTier"/>, <see cref="Puck.Abstractions.Presentation.PresentMode"/>,
/// <see cref="Puck.World.Protocol.WorldCapability"/>, and every <c>Puck.Commands</c> binding enum) — never on this
/// context's converter list. That is the point rather than a tidiness: a converter listed on a context binds THAT
/// context alone, so the same enum reached through a second context (Puck.Commands' own
/// <c>BindingProfileJsonContext</c>) would write a different token. Declaring it on the type decides the wire form
/// once, and every context that reaches the enum inherits the decision.
/// <c>UseStringEnumConverter</c> writes by name too but has no <c>allowIntegerValues</c> knob, so it still accepts a
/// numeric wire value on read. <see cref="Vector2"/>, <see cref="Vector3"/> and <see cref="Quaternion"/> ride
/// <see cref="Puck.Assets.Documents.Vector2JsonConverter"/>/<see cref="Puck.Assets.Documents.Vector3JsonConverter"/>/<see cref="Puck.Assets.Documents.QuaternionJsonConverter"/>
/// as <c>[x, y]</c>/<c>[x, y, z]</c>/<c>[x, y, z, w]</c> arrays — the same converters and spelling
/// <see cref="Puck.Assets.Documents.DocumentJsonOptions.Shared"/> registers for every other document family, so a
/// vector never carries two spellings depending which document it sits in — and
/// <see cref="Puck.World.Protocol.GrantSubject"/>/<see cref="Principal"/>/<see cref="Puck.World.Protocol.Grantee"/>
/// each ride a token converter (<see cref="GrantSubjectJsonConverter"/>/<see cref="PrincipalJsonConverter"/>/<see cref="GranteeJsonConverter"/>) so a
/// document-authored grant reads the same compact <c>world.grant</c> tokens rather than a raw field object.
/// </summary>
[JsonSerializable(typeof(WorldDefinition))]
[JsonSerializable(typeof(Puck.SignedDistance.SdfShadeDefinition))]
[JsonSerializable(typeof(Puck.SignedDistance.SdfSpatialDefinition))]
[JsonSerializable(typeof(Puck.SignedDistance.SdfSpatialOutput))]
[JsonSerializable(typeof(WorldPlacementScatter))]
[JsonSerializable(typeof(CellValueJsonConverter.IntShape))]
[JsonSerializable(typeof(CellValueJsonConverter.FixedShape))]
[JsonSerializable(typeof(CellValueJsonConverter.BoolShape))]
[JsonSerializable(typeof(CellValueJsonConverter.TextShape))]
[JsonSerializable(typeof(CellValueJsonConverter.VectorShape))]
// puck.world.projection.v1 — the egress document (see WorldProjection). It rides this same context deliberately:
// one strictness policy, one enum regime, one Vector3 spelling for both document families.
[JsonSerializable(typeof(WorldProjectionDocument))]
[JsonSerializable(typeof(WorldProjectionProvenance))]
[JsonSerializable(typeof(WorldProjectedInputModes))]
[JsonSerializable(typeof(WorldProjectedBodyRegister))]
[JsonSerializable(typeof(IReadOnlyList<WorldProjectedBodyRegister>))]
[JsonSerializable(typeof(IReadOnlyList<WorldSeatModeFamily>))]
[JsonSerializable(typeof(StateSpace[]))]
[JsonSerializable(typeof(WorldPrototypeContent))]
[JsonSerializable(typeof(WorldProjectedKit))]
// A projection's timeline travels alone in the delta that re-anchors its state clocks.
[JsonSerializable(typeof(WorldTimelineSection))]
// The row shapes the runtime mutation verbs parse as ONE inline-JSON argument — the same wire shape as the document
// section, so an editor/agent speaks one grammar. Every one is reachable from WorldDefinition already; these entries
// only expose the typed WorldJsonContext.Default.<Type> accessors the verbs deserialize through.
[JsonSerializable(typeof(WorldKit))]
[JsonSerializable(typeof(WorldScreen))]
[JsonSerializable(typeof(WorldMachine))]
[JsonSerializable(typeof(WorldCamera))]
// An authored camera rig is an ordered op-list program (the bodyMotionPrograms pattern promoted to cameras).
[JsonSerializable(typeof(WorldCameraProgram))]
[JsonSerializable(typeof(WorldCameraProgramOp))]
[JsonSerializable(typeof(WorldCameraSubject))]
// WorldCameraSubject's Placement, Entity and Seat share their simple names with WorldAnchor's arms, which the source
// generator would otherwise resolve to one generated accessor for both (SYSLIB1031). Naming these arms keeps both.
[JsonSerializable(typeof(WorldCameraSubject.Placement), TypeInfoPropertyName = "WorldCameraSubjectPlacement")]
[JsonSerializable(typeof(WorldCameraSubject.Entity), TypeInfoPropertyName = "WorldCameraSubjectEntity")]
[JsonSerializable(typeof(WorldCameraSubject.Seat), TypeInfoPropertyName = "WorldCameraSubjectSeat")]
[JsonSerializable(typeof(CellSetExpression.Board), TypeInfoPropertyName = "WorldCellSetBoard")]
[JsonSerializable(typeof(CellSetExpression.Family), TypeInfoPropertyName = "WorldCellSetFamily")]
[JsonSerializable(typeof(CellSetExpression.Zone), TypeInfoPropertyName = "WorldCellSetZone")]
[JsonSerializable(typeof(CellSetExpression.Everything), TypeInfoPropertyName = "WorldCellSetEverything")]
[JsonSerializable(typeof(CellSetExpression.Nothing), TypeInfoPropertyName = "WorldCellSetNothing")]
[JsonSerializable(typeof(CellSetExpression.Any), TypeInfoPropertyName = "WorldCellSetAny")]
[JsonSerializable(typeof(CellSetExpression.Both), TypeInfoPropertyName = "WorldCellSetBoth")]
[JsonSerializable(typeof(CellSetExpression.Complement), TypeInfoPropertyName = "WorldCellSetComplement")]
[JsonSerializable(typeof(CellSetExpression), TypeInfoPropertyName = "WorldCellSetExpression")]
[JsonSerializable(typeof(PatternNode.Symbol), TypeInfoPropertyName = "WorldPatternNodeSymbol")]
[JsonSerializable(typeof(PatternNode.AnySymbol), TypeInfoPropertyName = "WorldPatternNodeAnySymbol")]
[JsonSerializable(typeof(PatternNode.None), TypeInfoPropertyName = "WorldPatternNodeNone")]
[JsonSerializable(typeof(PatternNode.Except), TypeInfoPropertyName = "WorldPatternNodeExcept")]
[JsonSerializable(typeof(PatternNode.Nothing), TypeInfoPropertyName = "WorldPatternNodeNothing")]
[JsonSerializable(typeof(PatternNode.Sequence), TypeInfoPropertyName = "WorldPatternNodeSequence")]
[JsonSerializable(typeof(PatternNode.Choice), TypeInfoPropertyName = "WorldPatternNodeChoice")]
[JsonSerializable(typeof(PatternNode.Optional), TypeInfoPropertyName = "WorldPatternNodeOptional")]
[JsonSerializable(typeof(PatternNode.Star), TypeInfoPropertyName = "WorldPatternNodeStar")]
[JsonSerializable(typeof(PatternNode.Plus), TypeInfoPropertyName = "WorldPatternNodePlus")]
[JsonSerializable(typeof(PatternNode.Repeat), TypeInfoPropertyName = "WorldPatternNodeRepeat")]
[JsonSerializable(typeof(PatternNode.Both), TypeInfoPropertyName = "WorldPatternNodeBoth")]
[JsonSerializable(typeof(PatternNode.Complement), TypeInfoPropertyName = "WorldPatternNodeComplement")]
// The seat rig's input-policy sibling; this entry exposes the typed accessor world.view.look deserializes through.
[JsonSerializable(typeof(WorldSeatCameraFeel))]
[JsonSerializable(typeof(WorldSeatViewControl))]
[JsonSerializable(typeof(WorldViewDefaults))]
[JsonSerializable(typeof(WorldViewLayout))]
[JsonSerializable(typeof(WorldViewGraph))]
[JsonSerializable(typeof(WorldSpawnPoint[]))]
[JsonSerializable(typeof(WorldMotionDefaults))]
[JsonSerializable(typeof(WorldRenderDefaults))]
[JsonSerializable(typeof(WorldAddonRow))]
// The per-world binding overlay row the world.row.set bindingOverlays verb parses as ONE inline-JSON argument — the same wire
// shape as the document section. Its BindingProfileDocument (from Puck.Commands) is registered explicitly so source-gen
// emits its metadata for both the canonical writer and the verb accessor. That metadata is generated here rather
// than borrowed from Puck.Commands.BindingProfileJsonContext (a source-gen context cannot delegate a type to
// another context), but the two agree by construction: every bespoke spelling in that graph — CommandValue,
// ChannelRef, DocumentIdentifier, and each binding enum — is declared on the TYPE, so neither context is free to
// spell one differently. Puck.World.Schema.Tests pins the agreement on the shipped basis world's own bindings.
[JsonSerializable(typeof(WorldBindingOverlay))]
[JsonSerializable(typeof(BindingProfileDocument))]
// The creation/placement rows (the world.row.set creations / world.row.set placements payload shapes). The embedded
// puck.creation.v2 document rides CreationDocumentJsonConverter — its OWN canonical serializer — never this context's
// member policies (see the converter's remarks).
[JsonSerializable(typeof(WorldPrototype))]
[JsonSerializable(typeof(WorldPresentationRows))]
[JsonSerializable(typeof(WorldPrototypeMesh))]
[JsonSerializable(typeof(WorldPlacement))]
[JsonSerializable(typeof(WorldPlacementSurface))]
[JsonSerializable(typeof(WorldPlacementSpatialVolume))]
[JsonSerializable(typeof(WorldPlacementReflowRequest))]
[JsonSerializable(typeof(WorldSpatialShape))]
// The editor/authoring policy row (the world.row.set authoring payload shape).
[JsonSerializable(typeof(WorldPlacementPolicyDefaults))]
// The contact-solver tuning (the world.row.set collision payload shape) and the velocity-response array (a kit row's
// own, via world.row.set kits). Both are also reachable from WorldDefinition/WorldMotion already; these entries
// expose the typed accessors.
[JsonSerializable(typeof(WorldCollision))]
[JsonSerializable(typeof(WorldCollider))]
[JsonSerializable(typeof(WorldShaping[]))]
// The audio sections: the speaker row + tune/patch asset REFERENCE rows + the audio defaults (the world.row.set
// speakers / world.row.set tunes / world.row.set patches / world.row.set audio payload shapes). WorldTune/WorldPatch
// are plain name/source/hash rows — no embedded document, no bridging converter (see WorldMusicRow, registered
// below, for the same shape).
[JsonSerializable(typeof(WorldSpeaker))]
// The speaker union's nested kinds collide by simple name with the camera/screen-source unions' (Fixed/Anchored and
// None/Machine); explicit TypeInfoPropertyName entries resolve the source-gen collision (SYSLIB1031).
[JsonSerializable(typeof(OverlayPredicate.Now), TypeInfoPropertyName = "OverlayPredicateNow")]
[JsonSerializable(typeof(OverlayPredicate.Recently), TypeInfoPropertyName = "OverlayPredicateRecently")]
[JsonSerializable(typeof(OverlayPredicate.All), TypeInfoPropertyName = "OverlayPredicateAll")]
[JsonSerializable(typeof(OverlayPredicate.Any), TypeInfoPropertyName = "OverlayPredicateAny")]
[JsonSerializable(typeof(OverlayPredicate.Not), TypeInfoPropertyName = "OverlayPredicateNot")]
[JsonSerializable(typeof(OverlayPredicate.Speaking), TypeInfoPropertyName = "OverlayPredicateSpeaking")]
[JsonSerializable(typeof(OverlayPredicate.Near), TypeInfoPropertyName = "OverlayPredicateNear")]
[JsonSerializable(typeof(OverlayPredicate.State), TypeInfoPropertyName = "OverlayPredicateState")]
[JsonSerializable(typeof(OverlayPredicate.Reading), TypeInfoPropertyName = "OverlayPredicateReading")]
[JsonSerializable(typeof(OverlaySubject.Seat), TypeInfoPropertyName = "OverlaySubjectSeat")]
[JsonSerializable(typeof(OverlaySubject.Placement), TypeInfoPropertyName = "OverlaySubjectPlacement")]
[JsonSerializable(typeof(OverlaySubject.Entity), TypeInfoPropertyName = "OverlaySubjectEntity")]
[JsonSerializable(typeof(OverlaySubject.AnySeat), TypeInfoPropertyName = "OverlaySubjectAnySeat")]
[JsonSerializable(typeof(OverlaySubject.RecentSpeaker), TypeInfoPropertyName = "OverlaySubjectRecentSpeaker")]
[JsonSerializable(typeof(WorldAnchor.Seat), TypeInfoPropertyName = "WorldAnchorSeat")]
[JsonSerializable(typeof(WorldAnchor.RecentSpeaker), TypeInfoPropertyName = "WorldAnchorRecentSpeaker")]
[JsonSerializable(typeof(WorldRenderLight))]
[JsonSerializable(typeof(WorldRenderLight.Directional), TypeInfoPropertyName = "WorldRenderLightDirectional")]
[JsonSerializable(typeof(WorldRenderLight.Rim), TypeInfoPropertyName = "WorldRenderLightRim")]
// WorldRenderLight.Point and WorldMarkerSource.Point share a simple name (see the WorldCameraSubject.Placement
// note above) — named explicitly.
[JsonSerializable(typeof(WorldRenderLight.Point), TypeInfoPropertyName = "WorldRenderLightPoint")]
[JsonSerializable(typeof(WorldRenderLight.Tube), TypeInfoPropertyName = "WorldRenderLightTube")]
[JsonSerializable(typeof(WorldRenderSkyLayer))]
[JsonSerializable(typeof(WorldRenderSkyLayer.Gradient), TypeInfoPropertyName = "WorldRenderSkyLayerGradient")]
[JsonSerializable(typeof(WorldRenderSkyLayer.Disc), TypeInfoPropertyName = "WorldRenderSkyLayerDisc")]
[JsonSerializable(typeof(WorldRenderSkyLayer.Stars), TypeInfoPropertyName = "WorldRenderSkyLayerStars")]
[JsonSerializable(typeof(WorldRenderSkyLayer.Clouds), TypeInfoPropertyName = "WorldRenderSkyLayerClouds")]
[JsonSerializable(typeof(WorldRenderSkyLayer.Aurora), TypeInfoPropertyName = "WorldRenderSkyLayerAurora")]
[JsonSerializable(typeof(WorldRenderSkyLayer.Noise), TypeInfoPropertyName = "WorldRenderSkyLayerNoise")]
[JsonSerializable(typeof(WorldRenderSkyLayer.Pattern), TypeInfoPropertyName = "WorldRenderSkyLayerPattern")]
[JsonSerializable(typeof(WorldRenderSkyLayer.Panel), TypeInfoPropertyName = "WorldRenderSkyLayerPanel")]
[JsonSerializable(typeof(WorldRenderSkyLayer.Panorama), TypeInfoPropertyName = "WorldRenderSkyLayerPanorama")]
[JsonSerializable(typeof(WorldRenderSkyLayer.View), TypeInfoPropertyName = "WorldRenderSkyLayerView")]
[JsonSerializable(typeof(WorldRenderSkyLayer.Far), TypeInfoPropertyName = "WorldRenderSkyLayerFar")]
[JsonSerializable(typeof(WorldCameraAnchorCandidate))]
[JsonSerializable(typeof(WorldLookCue))]
[JsonSerializable(typeof(WorldFormTransition))]
[JsonSerializable(typeof(WorldFormEffect))]
[JsonSerializable(typeof(WorldFormSwitch))]
[JsonSerializable(typeof(WorldHudFrameCandidate))]
[JsonSerializable(typeof(WorldSpeaker.Fixed), TypeInfoPropertyName = "WorldSpeakerFixed")]
[JsonSerializable(typeof(WorldSpeaker.Anchored), TypeInfoPropertyName = "WorldSpeakerAnchored")]
[JsonSerializable(typeof(WorldSpeakerSource.None), TypeInfoPropertyName = "WorldSpeakerSourceNone")]
[JsonSerializable(typeof(WorldSpeakerSource.Machine), TypeInfoPropertyName = "WorldSpeakerSourceMachine")]
[JsonSerializable(typeof(WorldTune))]
[JsonSerializable(typeof(WorldPatch))]
// puck.music.v1 is referenced, never embedded — a plain Name/Source/Hash row, no bridging converter.
[JsonSerializable(typeof(WorldMusicRow))]
[JsonSerializable(typeof(WorldAudioDefaults))]
[JsonSerializable(typeof(WorldAudioCue))]
// The probes section rows (the document `probes` section) and the frame-source vocabulary a probe socket shares
// with a screen row's own Camera/View/Probe/Capture arms. WorldFrameSource is registered explicitly so
// WorldProbe.Inputs' dictionary values (and this suite's own round-trip law) reach it through a typed
// WorldJsonContext.Default accessor; WorldScreenSource.Probe collides by simple name with
// WorldProbeParameterTarget.Probe, so its TypeInfoPropertyName entry (below) resolves that source-gen collision
// (SYSLIB1031), following the WorldSpeaker/WorldLook precedent above.
[JsonSerializable(typeof(WorldProbe))]
[JsonSerializable(typeof(WorldFrameSource), TypeInfoPropertyName = "WorldFrameSource")]
[JsonSerializable(typeof(WorldProbeBinding.Axis), TypeInfoPropertyName = "WorldProbeBindingAxis")]
[JsonSerializable(typeof(WorldProbeBinding.Parameter), TypeInfoPropertyName = "WorldProbeBindingParameter")]
[JsonSerializable(typeof(WorldProbeBinding.Control), TypeInfoPropertyName = "WorldProbeBindingControl")]
[JsonSerializable(typeof(WorldProbeParameterTarget.Post), TypeInfoPropertyName = "WorldProbeParameterTargetPost")]
[JsonSerializable(typeof(WorldProbeParameterTarget.Probe), TypeInfoPropertyName = "WorldProbeParameterTargetProbe")]
[JsonSerializable(typeof(WorldScreenSource.Probe), TypeInfoPropertyName = "WorldScreenSourceProbe")]
// The shipped image producers' settings shapes, which a producer source's settings object binds to
// (WorldImageProducerSettings.Bind). None is reachable from WorldDefinition: a producer's settings are the producer's,
// not the document model's.
[JsonSerializable(typeof(WorldCameraSettings))]
[JsonSerializable(typeof(WorldCaptureSettings))]
[JsonSerializable(typeof(WorldQrSettings))]
[JsonSerializable(typeof(WorldColorSettings))]
[JsonSerializable(typeof(WorldTestPatternSettings))]
// The host-section defaults row (the world.row.set host payload shape + the document `host` section). WorldBackendPreference
// and the surface format ride explicit name-map converters (below) rather than the camelCase enum policy, which would emit
// "directX" / "r8G8B8A8Unorm"; PresentMode keeps the generic camelCase converter (immediate/adaptive/…).
[JsonSerializable(typeof(WorldHostDefaults))]
// The LOOK rows (the world.row.set looks payload shape + the document `looks`/`lookAssignment` sections). The polymorphic
// look-source derived types carry explicit TypeInfoPropertyName entries so the source-gen simple names never collide
// with WorldPrototype / other "Catalog"/"Creation" nouns (SYSLIB1031), following the WorldSpeaker precedent above.
[JsonSerializable(typeof(WorldLook))]
[JsonSerializable(typeof(WorldLookSource.None), TypeInfoPropertyName = "WorldLookSourceNone")]
[JsonSerializable(typeof(WorldLookSource.Creation), TypeInfoPropertyName = "WorldLookSourceCreation")]
// The dynamics section rows (the world.row.set dynamics payload shape). Also reachable from WorldDefinition already;
// this entry exposes the typed WorldJsonContext.Default.DynamicsRow accessor the verb deserializes through.
[JsonSerializable(typeof(DynamicsRow))]
// The curves section rows (the world.row.set curves payload shape). Also reachable from WorldDefinition already;
// this entry exposes the typed WorldJsonContext.Default.WorldCurveRow accessor the verb deserializes through.
[JsonSerializable(typeof(WorldCurveRow))]
[JsonSerializable(typeof(WorldDistribution))]
[JsonSerializable(typeof(WorldDistributionRegion.Disc), TypeInfoPropertyName = "WorldDistributionRegionDisc")]
[JsonSerializable(typeof(WorldDistributionRegion.Points), TypeInfoPropertyName = "WorldDistributionRegionPoints")]
[JsonSerializable(typeof(WorldDistributionRegion.Lattice), TypeInfoPropertyName = "WorldDistributionRegionLattice")]
[JsonSerializable(typeof(WorldDistributionRegion.Noise), TypeInfoPropertyName = "WorldDistributionRegionNoise")]
// The hud section rows (the world.row.set hud.panels / world.row.set hud.defaults payload shapes; an element rides its panel row). Also
// reachable from WorldDefinition already; these entries expose the typed WorldJsonContext.Default.<Type> accessors.
[JsonSerializable(typeof(WorldHudPanel))]
[JsonSerializable(typeof(WorldHudElement))]
[JsonSerializable(typeof(WorldHudDefaults))]
// The state section rows (the world.row.set state payload shape). Also reachable from WorldDefinition already; this entry
// exposes the typed WorldJsonContext.Default.WorldStateRow accessor the verb deserializes through. WorldStateRow is
// one sealed record (the CELL substrate) with ONE authored JSON shape — no $type discriminator at all — hand-written
// in WorldStateRowJsonConverter so the `value`-vs-`cells` exclusivity and the decimal fixed-point spelling refuse by
// name rather than defaulting.
// The row's own name and kind — hand-parsed by StateRowJsonConverter<TRow>, never an ordinarily reachable
// property, so its own IJsonSchemaNodeConverter.BuildSchema needs an explicit root to export either through.
[JsonSerializable(typeof(CellName))]
[JsonSerializable(typeof(CellKind))]
[JsonSerializable(typeof(StateOverflow))]
[JsonSerializable(typeof(WorldStateRow))]
[JsonSerializable(typeof(WorldStateSection))]
// The stochastic SOURCE family — reachable both as a document `generators` row and inline inside a site's draw
// facet. Registered on its own so WorldStateRowJsonConverter can read/write the facet through a typed accessor (the
// row converter is hand-written; its nested objects are ordinary strict-parsed STJ).
[JsonSerializable(typeof(StateGenerator))]
// The authored-randomness facet a state row (WorldStateRow.Draw), the population section
// (bodies.capacityRow reading a boot-drawn row), or the host section (WorldHostDefaults.BackendDraw) may declare.
[JsonSerializable(typeof(Draw), TypeInfoPropertyName = "StateDraw")]
[JsonSerializable(typeof(WorldStateFieldTrait))]
[JsonSerializable(typeof(StateDomain))]
// Disambiguates the generated type-info property name from LatticeTopology.Ring, an unrelated type
// sharing the simple name "Ring" (see SYSLIB1031).
[JsonSerializable(typeof(StateDomain.Ring), TypeInfoPropertyName = "WorldStateDomainRing")]
[JsonSerializable(typeof(StateDomain.Tally), TypeInfoPropertyName = "WorldStateDomainTally")]
[JsonSerializable(typeof(StateDomain.Window), TypeInfoPropertyName = "WorldStateDomainWindow")]
[JsonSerializable(typeof(WindowMonoid))]
[JsonSerializable(typeof(StateTransform))]
[JsonSerializable(typeof(WorldObservedRow[]))]
[JsonSerializable(typeof(StatePhase))]
[JsonSerializable(typeof(StateVisibility))]
[JsonSerializable(typeof(StateKnowledge))]
[JsonSerializable(typeof(StateObservation))]
[JsonSerializable(typeof(LatticeTopology))]
[JsonSerializable(typeof(WorldFieldTopology))]
// Disambiguates the generated type-info property name from WorldCollider.Box, an unrelated type sharing the simple
// name "Box" (see SYSLIB1031).
[JsonSerializable(typeof(LatticeTopology.Box), TypeInfoPropertyName = "WorldStateLatticeTopologyBox")]
// The continuous-accumulation trait a state row's SLOT cell, or (independently) any of a keyed row's OWN cells, may
// declare — read/written by WorldStateRowJsonConverter through this typed accessor, the same "hand-written row,
// ordinary strict-parsed nested object" split the generator table above already uses, at either grain.
[JsonSerializable(typeof(StateAdvance))]
[JsonSerializable(typeof(StateCycle))]
// The derived-board trait a CellsOf-domain row may declare — same "hand-written row, ordinary strict-parsed nested
// object" split.
[JsonSerializable(typeof(StateInverse))]
// The rules section rows (the world.row.set rules payload shape). Also reachable from WorldDefinition already; this entry
// exposes the typed WorldJsonContext.Default.WorldRule accessor the verb deserializes through.
[JsonSerializable(typeof(WorldRule))]
// The world-registered action arms (WorldFactsVocabulary): registered onto ActionEffect/ActionPredicate at
// resolution by WorldJsonVocabulary.Extend, so each needs its own metadata here.
[JsonSerializable(typeof(WorldEffect.SetVerticalVelocity))]
[JsonSerializable(typeof(WorldEffect.ScaleVerticalVelocity))]
[JsonSerializable(typeof(WorldEffect.PlanarImpulse))]
[JsonSerializable(typeof(WorldEffect.TimedMove))]
[JsonSerializable(typeof(WorldEffect.StartTimer))]
[JsonSerializable(typeof(WorldEffect.Designate))]
[JsonSerializable(typeof(WorldEffect.EmitCue))]
[JsonSerializable(typeof(WorldEffect.ConsumeInput))]
[JsonSerializable(typeof(WorldEffect.ApplyRigidImpulse))]
[JsonSerializable(typeof(WorldEffect.PaintField))]
[JsonSerializable(typeof(WorldEffect.UpsertHudPanel))]
[JsonSerializable(typeof(WorldEffect.RemoveHudPanel))]
[JsonSerializable(typeof(WorldEffect.UpsertPlacement))]
[JsonSerializable(typeof(WorldEffect.RemovePlacement))]
[JsonSerializable(typeof(WorldEffect.Save))]
[JsonSerializable(typeof(WorldEffect.Pose))]
[JsonSerializable(typeof(WorldEffect.PoseCell))]
[JsonSerializable(typeof(WorldEffect.SetIdentityFact))]
[JsonSerializable(typeof(WorldEffect.ClaimIdentityRecord))]
[JsonSerializable(typeof(WorldEffect.ClaimIdentityPair))]
[JsonSerializable(typeof(WorldEffect.SetIdentityRecord))]
[JsonSerializable(typeof(WorldEffect.ReleaseIdentityRecord))]
[JsonSerializable(typeof(WorldEffect.SetBodyState))]
[JsonSerializable(typeof(WorldEffect.HoldProducer))]
[JsonSerializable(typeof(WorldEffect.ReleaseProducer))]
[JsonSerializable(typeof(WorldIdentityFacts))]
[JsonSerializable(typeof(WorldPredicate.Now))]
[JsonSerializable(typeof(WorldPredicate.Recently))]
[JsonSerializable(typeof(WorldPredicate.TimerElapsed))]
[JsonSerializable(typeof(WorldPredicate.Held))]
// The inputHold section row (the world.row.set inputHold payload shape + the document `inputHold` section) — its
// AUTHORED shape (seconds, never the compiled simulation-tick fields WorldInputHoldSettings carries; see
// WorldInputHoldAuthoring's remarks). WorldInputHoldSettings itself is never a JSON target any more (nothing
// serializes the compiled shape directly), so it carries no entry here.
[JsonSerializable(typeof(WorldInputHoldAuthoring))]
[JsonSerializable(typeof(WorldInputHoldParticipantAuthoring))]
// The groups section (the world.row.set groups.kinds payload shape). Also reachable from WorldDefinition already; this entry
// exposes the typed WorldJsonContext.Default.WorldGroupKind accessor the verb deserializes through.
[JsonSerializable(typeof(WorldGroupsSection))]
[JsonSerializable(typeof(WorldGroupKind))]
[JsonSerializable(typeof(WorldGroup))]
[JsonSerializable(typeof(WorldOwnership))]
// The properties/interactions sections (the world.row.set interactions.interactions payload shape). Also reachable from WorldDefinition
// already; this entry exposes the typed WorldJsonContext.Default.WorldInteraction accessor the verb deserializes
// through. WorldPropertyRegistrySection needs no accessor of its own — world.row.set properties.names/world.row.remove properties.names take a bare name,
// never an inline-JSON row.
[JsonSerializable(typeof(WorldPropertyRegistrySection))]
[JsonSerializable(typeof(WorldInteractionsSection))]
[JsonSerializable(typeof(WorldInteraction))]
[JsonSerializable(typeof(WorldFieldsSection))]
[JsonSerializable(typeof(WorldReaction))]
[JsonSerializable(typeof(WorldFieldRow))]
[JsonSerializable(typeof(WorldLatticeFill))]
[JsonSerializable(typeof(WorldAdjacency))]
[JsonSerializable(typeof(WorldAdjacencyBoundary))]
// The signed border claim's payload shape — a separate document family, sharing this context's strictness and
// Vector3/enum spellings so a boundary reads identically here and in the world document.
[JsonSerializable(typeof(WorldCounterpartAttestation))]
// The silo document (puck.silo.configuration.v1) — a separate document family (Puck.World.Silo's own composition input,
// never embedded in or referenced from a world document), sharing this context's strictness and naming policy so
// its own JSON Schema generation rides the same exporter machinery as every world-document family.
[JsonSerializable(typeof(WorldSiloDefinition))]
// A local World's issuer configuration (--issuer-config-file), the same shape as the silo document's issuer member.
[JsonSerializable(typeof(WorldIssuerConfiguration))]
// The counters report (puck.counters.report.v1) — the document `puck counters` writes and compares, sharing this
// context's strictness so a foreign or damaged report is refused by name, and its schema rides the same exporter.
[JsonSerializable(typeof(WorldCountersReport))]
[JsonSourceGenerationOptions(
    // Puck.Commands' own types are absent from this list deliberately: CommandValue and every binding enum carry
    // their converter at their own declaration now (Puck.Commands references Puck.Abstractions for exactly that),
    // so this context and Puck.Commands.BindingProfileJsonContext read the shape off the TYPE rather than each
    // repeating a registration the other could drift from.
    Converters = new[] { typeof(Puck.Assets.Documents.Vector2JsonConverter), typeof(Puck.Assets.Documents.Vector3JsonConverter), typeof(Puck.Assets.Documents.QuaternionJsonConverter), typeof(CreationDocumentJsonConverter), typeof(WorldBackendPreferenceJsonConverter), typeof(SurfaceFormatJsonConverter), typeof(GrantSubjectJsonConverter), typeof(PrincipalJsonConverter), typeof(GranteeJsonConverter), typeof(MutationKindMaskJsonConverter), typeof(DocumentWriteMaskJsonConverter), typeof(WorldStateRowJsonConverter), typeof(SafeNameJsonConverter), typeof(CellNameJsonConverter), typeof(WorldDestinationDurabilityJsonConverter), typeof(WorldPortalTravelJsonConverter), typeof(WorldPortalArrivalJsonConverter), typeof(WorldDestinationScopeJsonConverter), typeof(StrictEnumConverter<Puck.SignedDistance.SdfSolidPrimitive>), typeof(StrictEnumConverter<Puck.SignedDistance.SdfPrismProfileKind>), typeof(StrictEnumConverter<Puck.SignedDistance.SdfLift>), typeof(StrictEnumConverter<Puck.SignedDistance.SdfIndirectTier>), typeof(StrictEnumConverter<Puck.Commands.SourceFit>) },
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    // The OTHER half of strict parse. UnmappedMemberHandling below refuses a member the model does not have; this
    // refuses a member the model REQUIRES and the document does not carry. Without it, a constructor parameter with
    // no C# default is silently filled — an enum lands on 0, a reference on null — so the generated schema (which
    // marks such a parameter `required`, correctly) and the loader would disagree about the contract, and the
    // document would lose the argument with absence answered by someone else's numbers, invisible to any battery.
    //
    // A member is required exactly when it is neither nullable nor defaulted, everywhere in the document graph
    // (WorldJsonContext.OptionalWhenNullable lifts the nullable ones, which the serializer alone would require).
    // There is no third state, which is the point.
    RespectRequiredConstructorParameters = true,
    // The context-wide default: an unmapped member on ANY row in the graph is a hard parse failure, not a silent
    // drop. WorldDefinition's [JsonExtensionData] root carve-out (see the type doc above) is the only exception —
    // STJ routes a root-level unmapped member there regardless of this setting.
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    NewLine = "\n",
    WriteIndented = true
)]
internal sealed partial class WorldJsonSourceContext : JsonSerializerContext {
}

/// <summary>The serializer every world document, verb payload, and wire codec reads and writes through: the
/// source-generated metadata of <see cref="WorldJsonSourceContext"/> plus the arms the document adds at runtime to
/// the engine's polymorphic bases (<see cref="WorldJsonVocabulary"/>) and the flat spelling of a vector space
/// (<see cref="StateSpace.ExtendJson"/>). The typed accessors mirror the generated
/// context's, resolved through <see cref="Options"/> so every nested shape sees the same extended resolver.</summary>
public sealed class WorldJsonContext : IJsonTypeInfoResolver {
    /// <summary>Gets the type info for <see cref="BindingProfileDocument"/>.</summary>
    public JsonTypeInfo<BindingProfileDocument> BindingProfileDocument => For<BindingProfileDocument>();
    /// <summary>Gets the type info for <see cref="BodyMotionProgram"/>.</summary>
    public JsonTypeInfo<BodyMotionProgram> BodyMotionProgram => For<BodyMotionProgram>();
    /// <summary>Gets the type info for <see cref="Puck.State.CellSetExpression"/>, a <c>sets</c> row's expression.</summary>
    public JsonTypeInfo<CellSetExpression> CellSetExpression => For<CellSetExpression>();
    /// <summary>Gets the one shared instance.</summary>
    public static WorldJsonContext Default => Authored;

    /// <summary>The document contract for source, published worlds and console declarations.</summary>
    public static WorldJsonContext Authored { get; } = new(untrusted: false);

    /// <summary>Gets the type info for <see cref="Draw"/>.</summary>
    public JsonTypeInfo<Draw> Draw => For<Draw>();
    /// <summary>Gets the type info for <see cref="DynamicsRow"/>.</summary>
    public JsonTypeInfo<DynamicsRow> DynamicsRow => For<DynamicsRow>();
    /// <summary>Gets the type info for <see cref="LatticeTopology"/>.</summary>
    public JsonTypeInfo<LatticeTopology> LatticeTopology => For<LatticeTopology>();
    /// <summary>Gets the read-only options carrying the extended resolver.</summary>
    public JsonSerializerOptions Options { get; }
    /// <summary>Gets the type info for <see cref="Puck.State.PatternNode"/>, a <c>patterns</c> row's match.</summary>
    public JsonTypeInfo<PatternNode> PatternNode => For<PatternNode>();

    /// <summary>Gets the instance a payload from an untrusted peer is read through: it refuses a duplicated member and
    /// a null where the model declares a non-nullable reference, besides everything <see cref="Default"/> refuses.
    /// Only reads go through it; the authority writes through <see cref="Default"/>.</summary>
    public static WorldJsonContext Untrusted { get; } = new(untrusted: true);

    /// <summary>Gets the type info for <see cref="StateAdvance"/>.</summary>
    public JsonTypeInfo<StateAdvance> StateAdvance => For<StateAdvance>();
    /// <summary>Gets the type info for <see cref="StateCycle"/>.</summary>
    public JsonTypeInfo<StateCycle> StateCycle => For<StateCycle>();
    /// <summary>Gets the type info for <see cref="StateDomain"/>.</summary>
    public JsonTypeInfo<StateDomain> StateDomain => For<StateDomain>();
    /// <summary>Gets the type info for <see cref="StateKnowledge"/>.</summary>
    public JsonTypeInfo<StateKnowledge> StateKnowledge => For<StateKnowledge>();
    /// <summary>Gets the type info for <see cref="StateObservation"/>.</summary>
    public JsonTypeInfo<StateObservation> StateObservation => For<StateObservation>();
    /// <summary>Gets the type info for <see cref="StatePhase"/>.</summary>
    public JsonTypeInfo<StatePhase> StatePhase => For<StatePhase>();
    /// <summary>Gets the type info for <see cref="StateTransform"/>.</summary>
    public JsonTypeInfo<StateTransform> StateTransform => For<StateTransform>();
    /// <summary>Gets the type info for <see cref="StateVisibility"/>.</summary>
    public JsonTypeInfo<StateVisibility> StateVisibility => For<StateVisibility>();
    /// <summary>Gets the type info for <see cref="ExpressionProgram"/>.</summary>
    public JsonTypeInfo<ExpressionProgram> ExpressionProgram => For<ExpressionProgram>();
    /// <summary>Gets the type info for <see cref="WorldAddonRow"/>.</summary>
    public JsonTypeInfo<WorldAddonRow> WorldAddonRow => For<WorldAddonRow>();
    /// <summary>Gets the type info for <see cref="WorldAudioDefaults"/>.</summary>
    public JsonTypeInfo<WorldAudioDefaults> WorldAudioDefaults => For<WorldAudioDefaults>();
    /// <summary>Gets the type info for <see cref="WorldBindingOverlay"/>.</summary>
    public JsonTypeInfo<WorldBindingOverlay> WorldBindingOverlay => For<WorldBindingOverlay>();
    /// <summary>Gets the type info for <see cref="WorldCamera"/>.</summary>
    public JsonTypeInfo<WorldCamera> WorldCamera => For<WorldCamera>();
    /// <summary>Gets the type info for <see cref="WorldCameraProgram"/>.</summary>
    public JsonTypeInfo<WorldCameraProgram> WorldCameraProgram => For<WorldCameraProgram>();
    /// <summary>Gets the type info for <see cref="WorldCollision"/>.</summary>
    public JsonTypeInfo<WorldCollision> WorldCollision => For<WorldCollision>();
    /// <summary>Gets the type info for <see cref="WorldCounterpartAttestation"/>.</summary>
    public JsonTypeInfo<WorldCounterpartAttestation> WorldCounterpartAttestation => For<WorldCounterpartAttestation>();
    /// <summary>Gets the type info for <see cref="WorldCurveRow"/>.</summary>
    public JsonTypeInfo<WorldCurveRow> WorldCurveRow => For<WorldCurveRow>();
    /// <summary>Gets the type info for <see cref="WorldDefinition"/>.</summary>
    public JsonTypeInfo<WorldDefinition> WorldDefinition => For<WorldDefinition>();
    /// <summary>The canonical presentation-program payload used by the default-program lever.</summary>
    public JsonTypeInfo<Puck.SignedDistance.SdfShadeDefinition> SdfShadeDefinition => For<Puck.SignedDistance.SdfShadeDefinition>();
    /// <summary>Gets the source-generated type info for a complete state declaration and continuation.</summary>
    public JsonTypeInfo<WorldStateSection> WorldStateSection => For<WorldStateSection>();
    /// <summary>Gets the type info for <see cref="WorldFrameSource"/>.</summary>
    public JsonTypeInfo<WorldFrameSource> WorldFrameSource => For<WorldFrameSource>();
    /// <summary>Gets the type info for <see cref="WorldGroupKind"/>.</summary>
    public JsonTypeInfo<WorldGroupKind> WorldGroupKind => For<WorldGroupKind>();
    /// <summary>Gets the type info for <see cref="WorldHostDefaults"/>.</summary>
    public JsonTypeInfo<WorldHostDefaults> WorldHostDefaults => For<WorldHostDefaults>();
    /// <summary>Gets the type info for <see cref="WorldHudDefaults"/>.</summary>
    public JsonTypeInfo<WorldHudDefaults> WorldHudDefaults => For<WorldHudDefaults>();
    /// <summary>Gets the type info for <see cref="WorldHudElement"/>.</summary>
    public JsonTypeInfo<WorldHudElement> WorldHudElement => For<WorldHudElement>();
    /// <summary>Gets the type info for <see cref="WorldHudPanel"/>.</summary>
    public JsonTypeInfo<WorldHudPanel> WorldHudPanel => For<WorldHudPanel>();
    /// <summary>Gets the type info for <see cref="WorldInputHoldAuthoring"/>.</summary>
    public JsonTypeInfo<WorldInputHoldAuthoring> WorldInputHoldAuthoring => For<WorldInputHoldAuthoring>();
    /// <summary>Gets the type info for <see cref="WorldInputModes"/>.</summary>
    public JsonTypeInfo<WorldInputModes> WorldInputModes => For<WorldInputModes>();
    /// <summary>Gets the type info for <see cref="WorldInteraction"/>.</summary>
    public JsonTypeInfo<WorldInteraction> WorldInteraction => For<WorldInteraction>();
    /// <summary>Gets the type info for <see cref="WorldKit"/>.</summary>
    public JsonTypeInfo<WorldKit> WorldKit => For<WorldKit>();
    /// <summary>Gets the type info for <see cref="WorldLook"/>.</summary>
    public JsonTypeInfo<WorldLook> WorldLook => For<WorldLook>();
    /// <summary>Gets the metadata for an independently hosted machine declaration.</summary>
    public JsonTypeInfo<WorldMachine> WorldMachine => For<WorldMachine>();
    /// <summary>Gets the type info for <see cref="WorldMotionDefaults"/>.</summary>
    public JsonTypeInfo<WorldMotionDefaults> WorldMotionDefaults => For<WorldMotionDefaults>();
    /// <summary>Gets the type info for <see cref="WorldObservedRow"/> arrays.</summary>
    public JsonTypeInfo<WorldObservedRow[]> WorldObservedRowArray => For<WorldObservedRow[]>();
    /// <summary>Gets the type info for <see cref="WorldPatch"/>.</summary>
    public JsonTypeInfo<WorldPatch> WorldPatch => For<WorldPatch>();
    /// <summary>Gets the type info for <see cref="WorldPlacement"/>.</summary>
    public JsonTypeInfo<WorldPlacement> WorldPlacement => For<WorldPlacement>();
    /// <summary>Gets the type info for <see cref="WorldPlacementPolicyDefaults"/>.</summary>
    public JsonTypeInfo<WorldPlacementPolicyDefaults> WorldPlacementPolicyDefaults => For<WorldPlacementPolicyDefaults>();
    /// <summary>Gets the type info for <see cref="WorldProjectionDocument"/>.</summary>
    public JsonTypeInfo<WorldProjectionDocument> WorldProjectionDocument => For<WorldProjectionDocument>();
    /// <summary>Gets the type info for <see cref="WorldPrototype"/>.</summary>
    public JsonTypeInfo<WorldPrototype> WorldPrototype => For<WorldPrototype>();
    /// <summary>Gets the type info for a referenced prototype body.</summary>
    public JsonTypeInfo<WorldPrototypeContent> WorldPrototypeContent => For<WorldPrototypeContent>();
    /// <summary>Gets the type info for <see cref="WorldRenderDefaults"/>.</summary>
    public JsonTypeInfo<WorldRenderDefaults> WorldRenderDefaults => For<WorldRenderDefaults>();
    /// <summary>Gets the type info for <see cref="WorldRule"/>.</summary>
    public JsonTypeInfo<WorldRule> WorldRule => For<WorldRule>();
    /// <summary>Gets the type info for <see cref="WorldScreen"/>.</summary>
    public JsonTypeInfo<WorldScreen> WorldScreen => For<WorldScreen>();
    /// <summary>Gets the type info for <see cref="Puck.SignedDistance.SdfSpatialDefinition"/>.</summary>
    public JsonTypeInfo<Puck.SignedDistance.SdfSpatialDefinition> SdfSpatialDefinition => For<Puck.SignedDistance.SdfSpatialDefinition>();
    /// <summary>Gets the type info for <see cref="WorldSeatCameraFeel"/>.</summary>
    public JsonTypeInfo<WorldSeatCameraFeel> WorldSeatCameraFeel => For<WorldSeatCameraFeel>();
    /// <summary>Gets the type info for <see cref="WorldSeatViewControl"/>.</summary>
    public JsonTypeInfo<WorldSeatViewControl> WorldSeatViewControl => For<WorldSeatViewControl>();
    /// <summary>Gets the type info for <see cref="WorldViewDefaults"/>.</summary>
    public JsonTypeInfo<WorldViewDefaults> WorldViewDefaults => For<WorldViewDefaults>();
    /// <summary>Gets the type info for <see cref="WorldCountersReport"/>.</summary>
    public JsonTypeInfo<WorldCountersReport> WorldCountersReport => For<WorldCountersReport>();
    /// <summary>Gets the type info for <see cref="GpuDeviceIdentity"/>, as a counters report and <c>world.counters</c>
    /// spell it.</summary>
    public JsonTypeInfo<Puck.Abstractions.Gpu.GpuDeviceIdentity> GpuDeviceIdentity => For<Puck.Abstractions.Gpu.GpuDeviceIdentity>();
    /// <summary>Gets the type info for <see cref="WorldSiloDefinition"/>.</summary>
    public JsonTypeInfo<WorldSiloDefinition> WorldSiloDefinition => For<WorldSiloDefinition>();
    /// <summary>Gets the type info for <see cref="WorldIssuerConfiguration"/>.</summary>
    public JsonTypeInfo<WorldIssuerConfiguration> WorldIssuerConfiguration => For<WorldIssuerConfiguration>();
    /// <summary>Gets the type info for <see cref="WorldSpawnPoint"/> arrays.</summary>
    public JsonTypeInfo<WorldSpawnPoint[]> WorldSpawnPointArray => For<WorldSpawnPoint[]>();
    /// <summary>Gets the type info for <see cref="WorldSpeaker"/>.</summary>
    public JsonTypeInfo<WorldSpeaker> WorldSpeaker => For<WorldSpeaker>();
    /// <summary>Gets the type info for <see cref="WorldStateFieldTrait"/>.</summary>
    public JsonTypeInfo<WorldStateFieldTrait> WorldStateFieldTrait => For<WorldStateFieldTrait>();
    /// <summary>Gets the type info for <see cref="WorldStateRow"/>.</summary>
    public JsonTypeInfo<WorldStateRow> WorldStateRow => For<WorldStateRow>();
    /// <summary>Gets the type info for <see cref="WorldTimelineSection"/>.</summary>
    public JsonTypeInfo<WorldTimelineSection> WorldTimelineSection => For<WorldTimelineSection>();
    /// <summary>Gets the type info for <see cref="WorldTune"/>.</summary>
    public JsonTypeInfo<WorldTune> WorldTune => For<WorldTune>();
    /// <summary>Gets the type info for <see cref="WorldViewGraph"/>.</summary>
    public JsonTypeInfo<WorldViewGraph> WorldViewGraph => For<WorldViewGraph>();
    /// <summary>Gets the type info for <see cref="WorldViewLayout"/>.</summary>
    public JsonTypeInfo<WorldViewLayout> WorldViewLayout => For<WorldViewLayout>();
    /// <summary>Gets the type info for the <see cref="WorldViewDefaults.Post"/> list.</summary>
    public JsonTypeInfo<IReadOnlyList<WorldViewPostPass>> WorldViewPostPassList => For<IReadOnlyList<WorldViewPostPass>>();

    private WorldJsonContext(bool untrusted) {
        var options = new JsonSerializerOptions(options: WorldJsonSourceContext.Default.Options) {
            AllowDuplicateProperties = !untrusted,
            RespectNullableAnnotations = untrusted,
            TypeInfoResolver = WorldJsonSourceContext.Default
                .WithAddedModifier(modifier: WorldJsonVocabulary.Extend)
                .WithAddedModifier(modifier: StateSpace.ExtendJson)
                .WithAddedModifier(modifier: OptionalWhenNullable),
        };

        options.TypeInfoResolver = options.TypeInfoResolver.WithAddedModifier(modifier: static info => {
            if ((info.Type == typeof(Draw)) && (info.Properties.FirstOrDefault(predicate: p => (p.Name == "secret")) is { } runtime)) {
                info.Properties.Remove(item: runtime);
            }
        });
        options.MakeReadOnly();
        Options = options;
    }

    /// <summary>Makes a nullable constructor parameter optional in a document: <c>RespectRequiredConstructorParameters</c>
    /// marks every parameter without a C# default required, a nullable one included, though its absence has one
    /// meaning (null). A member is therefore required only when it is neither nullable nor defaulted. The serializer
    /// and <see cref="WorldModelShape"/> (the walk behind a missing-member refusal) read
    /// <see cref="JsonPropertyInfo.IsRequired"/> from the type info this modifier edits. A member that states
    /// <see cref="JsonRequiredAttribute"/> keeps it.</summary>
    /// <param name="typeInfo">The type info being resolved.</param>
    private static void OptionalWhenNullable(JsonTypeInfo typeInfo) {
        if (typeInfo.Kind != JsonTypeInfoKind.Object) {
            return;
        }

        foreach (var property in typeInfo.Properties) {
            if (
                property.IsRequired &&
                property.IsSetNullable &&
                (property.AssociatedParameter is not null) &&
                (property.AttributeProvider?.IsDefined(
                    attributeType: typeof(JsonRequiredAttribute),
                    inherit: true
                ) != true)
            ) {
                property.IsRequired = false;
            }
        }
    }

    /// <summary>Gets the type info for any type the world document's graph reaches, resolved through
    /// <see cref="Options"/> like every typed accessor here; a type outside the graph has no metadata and throws.</summary>
    /// <typeparam name="T">The type.</typeparam>
    /// <returns>The type info.</returns>
    /// <exception cref="NotSupportedException"><typeparamref name="T"/> is not in the document's graph.</exception>
    public JsonTypeInfo<T> For<T>() => ((JsonTypeInfo<T>)Options.GetTypeInfo(type: typeof(T)));
    /// <summary>Returns whether two values of the document's graph are the same as a document writes them: one instance,
    /// or two whose serialized bytes agree. The one structural equality for document records, whose generated equality
    /// compares their lists by reference.</summary>
    /// <typeparam name="T">The value's type, in the document's graph.</typeparam>
    /// <param name="left">The first value.</param>
    /// <param name="right">The second value.</param>
    /// <returns><see langword="true"/> when both write the same document form.</returns>
    /// <exception cref="NotSupportedException"><typeparamref name="T"/> is not in the document's graph.</exception>
    public bool SameForm<T>(T left, T right) {
        if (ReferenceEquals(objA: left, objB: right)) { return true; }
        var info = For<T>();

        return JsonSerializer.SerializeToUtf8Bytes(jsonTypeInfo: info, value: left).AsSpan().SequenceEqual(
            other: JsonSerializer.SerializeToUtf8Bytes(jsonTypeInfo: info, value: right));
    }
    /// <summary>Starts configuring the metadata a world boot reads first (<see cref="Default"/>'s
    /// <see cref="WorldDefinition"/> graph and the embedded creation document's), on one background thread at normal
    /// priority, so the configuration and the compilation of its generic instantiations overlap a boot's work before
    /// its first parse instead of running on the boot's own thread. A parse that arrives while the thread configures
    /// waits on the serializer's own lock rather than configuring a second time, so the thread never holds a boot back
    /// longer than doing the work itself would.</summary>
    /// <remarks>The configured metadata is the same metadata the first parse would have built, so nothing the thread
    /// does is visible in a document's bytes. A failure is left to the first parse to report: the serializer caches a
    /// configuration error and raises it again there.</remarks>
    /// <returns>The started thread.</returns>
    public static Thread StartPreparing() {
        var thread = new Thread(start: static () => {
            try {
                _ = Default.WorldDefinition;
                _ = Puck.World.Authoring.CreationJsonContext.Document.CreationDocument;
            } catch (Exception) {
                // The first parse configures again and reports the failure where the boot reads it.
            }
        }) {
            IsBackground = true,
            Name = "Puck.World Document Metadata",
        };

        thread.Start();

        return thread;
    }
    /// <inheritdoc/>
    public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options) => Options.TypeInfoResolver!.GetTypeInfo(
        options: options,
        type: type
    );
}
/// <summary>The arms the world document adds to the engine's polymorphic bases: each engine union declares only the
/// cases the state library owns, and this modifier appends the document's own cases under their discriminators
/// wherever <see cref="WorldJsonContext"/> resolves the base.</summary>
public static class WorldJsonVocabulary {
    /// <summary>Appends the document's derived arms to a resolved base type's polymorphism options.</summary>
    /// <param name="typeInfo">The type info being resolved.</param>
    public static void Extend(JsonTypeInfo typeInfo) {
        ArgumentNullException.ThrowIfNull(argument: typeInfo);

        if (
            (typeInfo.Type == typeof(LatticeTopology)) &&
            (typeInfo.PolymorphismOptions is { } lattices)
        ) {
            lattices.DerivedTypes.Add(item: new JsonDerivedType(
                derivedType: typeof(WorldFieldTopology),
                typeDiscriminator: "field"
            ));
        }
        WorldFactsVocabulary.Instance.ExtendJson(typeInfo: typeInfo);
    }
}

/// <summary>
/// Reads and writes a <see cref="MutationKindMask"/> as the same comma-separated kind-name token
/// <c>world.grant</c>'s <c>verbs:&lt;name,…&gt;</c> takes (<c>"UpsertStateRow,RemoveStateRow"</c>) rather than the
/// raw <c>{"bits":211106232532992}</c> object this context's member policies would emit. A raw lane is exactly where
/// the mask-vocabulary confusion this type's own remarks describe was invisible: two grant rows carrying
/// <c>{"bits":3}</c> mean entirely different things depending on their subject kind, and no reviewer can see it. A
/// name list cannot be misread, and an unknown name refuses by name at parse rather than folding to a silently
/// narrower mask.
/// </summary>
/// <summary>The shared shape behind a comma-separated declared-name lane: <c>Read</c> parses via the closed
/// subclass's own vocabulary and refuses an unrecognized name by it (never a silently narrower mask); <c>Write</c>
/// prints the same name list back.</summary>
internal abstract class NameListMaskJsonConverter<T> : JsonConverter<T>, IJsonSchemaNodeConverter where T : struct {
    /// <summary>Gets the mask's own noun, read into the refusal template as "a &lt;kind&gt; mask is …".</summary>
    protected abstract string MaskKind { get; }
    /// <summary>Gets the row noun an unrecognized name refuses against ("… names no declared &lt;noun&gt;.").</summary>
    protected abstract string Noun { get; }
    /// <summary>Gets a regex constraining the comma-separated wire form to the declared vocabulary, or
    /// <see langword="null"/> when the vocabulary is not reachable at schema-generation time (installed later by a
    /// module initializer this generator never runs).</summary>
    protected virtual string? SchemaPattern => null;
    /// <summary>Gets the declared vocabulary description read into the refusal template.</summary>
    protected abstract string Vocabulary { get; }

    /// <summary>Prints <paramref name="value"/>'s comma-separated name list.</summary>
    protected abstract string Describe(T value);
    /// <summary>Parses the comma-separated name list, reporting the first unrecognized name.</summary>
    protected abstract bool TryParse(string? text, out T mask, out string? unknown);

    /// <inheritdoc/>
    public JsonObject BuildSchema(Func<Type, JsonNode> exportType) {
        var obj = new JsonObject { ["type"] = "string" };

        if (SchemaPattern is { } pattern) {
            obj["pattern"] = pattern;
        }

        return obj;
    }
    /// <inheritdoc/>
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        var token = ((reader.TokenType == JsonTokenType.String)
            ? reader.GetString()
            : null
        );

        if (!TryParse(
            mask: out var mask,
            text: token,
            unknown: out var unknown
        )) {
            throw new JsonException(message: $"a {MaskKind} mask is a comma-separated list of {Vocabulary}; '{(string.IsNullOrEmpty(value: unknown)
                ? (token ?? "(absent)")
                : unknown)}' names no declared {Noun}.");
        }

        return mask;
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value: Describe(value: value));
}
internal sealed class MutationKindMaskJsonConverter : NameListMaskJsonConverter<MutationKindMask> {
    /// <inheritdoc/>
    protected override string MaskKind => "verb";
    /// <inheritdoc/>
    protected override string Noun => "mutation kind";
    /// <inheritdoc/>
    protected override string Vocabulary => "WorldMutation kind names (e.g. \"UpsertStateCell,RemoveStateCell\")";

    /// <inheritdoc/>
    protected override string Describe(MutationKindMask value) => value.Describe();
    /// <inheritdoc/>
    protected override bool TryParse(string? text, out MutationKindMask mask, out string? unknown) => MutationKindMask.TryParse(
        mask: out mask,
        text: text,
        unknown: out unknown
    );
}
/// <summary>
/// Reads and writes a <see cref="DocumentWriteMask"/> as the same comma-separated operation-name token
/// <c>world.grant</c>'s <c>writes:&lt;name,…&gt;</c> takes (<c>"Set,Add"</c>) — the cross-document durable-state
/// channel's own vocabulary, visibly different on the page from a
/// <see cref="MutationKindMaskJsonConverter">verb mask</see> rather than an identically-shaped bit lane.
/// </summary>
internal sealed class DocumentWriteMaskJsonConverter : NameListMaskJsonConverter<DocumentWriteMask> {
    /// <inheritdoc/>
    protected override string MaskKind => "write";
    /// <inheritdoc/>
    protected override string Noun => "operation";
    /// <inheritdoc/>
    protected override string SchemaPattern {
        get {
            var names = DocumentWriteMask.All.Describe().Split(separator: ',');
            var alternation = string.Join(
                separator: '|',
                values: names
            );

            return $"^({alternation})(,({alternation}))*$";
        }
    }
    /// <inheritdoc/>
    protected override string Vocabulary => DocumentWriteMask.All.Describe();

    /// <inheritdoc/>
    protected override string Describe(DocumentWriteMask value) => value.Describe();
    /// <inheritdoc/>
    protected override bool TryParse(string? text, out DocumentWriteMask mask, out string? unknown) => DocumentWriteMask.TryParse(
        mask: out mask,
        text: text,
        unknown: out unknown
    );
}
/// <summary>
/// Reads and writes <see cref="WorldStateRow"/> — the cell substrate's one C# type — as one authored JSON shape (see
/// <see cref="WorldStateRow"/>'s remarks): a <c>name</c>, a <c>kind</c> (<see cref="CellKind"/>'s own declared member
/// name), the optional envelope fields (<c>min</c>/<c>max</c>/<c>capacity</c>/<c>overflow</c>), and
/// either a bare <c>value</c> — sugar for the one cell keyed <see cref="StateRowShape.SlotKey"/> — or a <c>cells</c>
/// array of <c>{"key","value"}</c> objects. Two optional fields, never two discriminators: a row carrying both is
/// refused by name, as is a <c>value</c> beside a <c>capacity</c> (declaring a capacity is declaring a keyed row).
/// Omitting both is a declared-but-empty row. There is no <c>$type</c> and no <c>rows</c> member — the two retired
/// spellings of the pre-collapse shape refuse as unmapped members like any other stale field.
/// <para>A fixed-kind value (<c>value</c>, <c>min</c>, <c>max</c>, or a cell's own <c>value</c>) is a decimal string
/// parsed/formatted through
/// <see cref="FixedQ4816.TryParse(string?,IFormatProvider?,out FixedQ4816)"/>/<see cref="FixedQ4816.ToString()"/> —
/// never the raw Q48.16 bit pattern; only the per-cell mutation wire and the addon ABI channel convention stay raw
/// (see <c>Puck.World.Protocol.WorldMutation.UpsertStateCell</c>'s remarks). An int-kind value is a plain JSON
/// number (a timer's zero floor is <see cref="StateRowShape.Min"/>, enforced at validation, never a
/// parse-time concern here). Unmapped members and a wrong-shaped value are hard parse failures, by name, matching
/// every other row in the document graph's strict posture — a custom converter opts out of the context-wide
/// <c>UnmappedMemberHandling.Disallow</c> policy, so this converter re-implements it by hand.</para>
/// </summary>
/// <summary>The document row's wire shape: the engine's <see cref="StateRowJsonConverter{TRow}"/> plus the members
/// only a world reads, <c>gatesDrive</c> beside the flags and <c>field</c>/<c>verdict</c>/<c>witness</c> beside the traits.</summary>
internal sealed class WorldStateRowJsonConverter : StateRowJsonConverter<WorldStateRow> {
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, WorldStateRow value, JsonSerializerOptions options) =>
        base.Write(writer, value.InstallationInput, options);

    /// <inheritdoc/>
    protected override IReadOnlyList<string> SchemaCycleExclusiveMembers => ["field"];
    /// <inheritdoc/>
    protected override IReadOnlyList<string> SchemaDrawSiteMembers => ["field"];
    /// <inheritdoc/>
    protected override IReadOnlyList<ClaimedShapeMember> ClaimedShapeMembers { get; } = [
        new(After: "overflow", Name: "gatesDrive", Spelling: """ "gatesDrive":… """),
        new(After: "overflow", Name: "ruleOwned", Spelling: """ "ruleOwned":true """),
        new(After: "cycle", Name: "field", Spelling: """ "field":{"initial":…,"min":…,"max":…,"heightScale":…,"color":…,"paint":[…]} """),
        new(After: "inverse", Name: "verdict", Spelling: """ "verdict":{"gate":…,"status":…} """),
        new(After: "inverse", Name: "witness", Spelling: """ "witness":… """),
        new(After: "inverse", Name: "follows", Spelling: """ "follows":{"destination":…,"row":…} """),
    ];

    /// <inheritdoc/>
    protected override WorldStateRow Create(StateRow row, RowMembers members, JsonSerializerOptions options) => new(
        row: row,
        gatesDrive: (members.Claimed.TryGetValue(
            key: "gatesDrive",
            value: out var gatesDrive
        ) && RequireBool(
            context: $"state row '{members.Name}'.gatesDrive",
            element: gatesDrive
        )),
        field: (members.Claimed.TryGetValue(
            key: "field",
            value: out var field
        )
        ? ReadNested<WorldStateFieldTrait>(
                element: field,
                options: options,
                context: $"state row '{members.Name}'.field"
            )
        : null),
        verdict: (members.Claimed.TryGetValue(
            key: "verdict",
            value: out var verdict
        )
        ? ReadNested<WorldVerdictTrait>(
                element: verdict,
                options: options,
                context: $"state row '{members.Name}'.verdict"
            )
        : null),
        witness: (members.Claimed.TryGetValue(
            key: "witness",
            value: out var witness
        )
        ? ReadNested<CellName>(
                element: witness,
                options: options,
                context: $"state row '{members.Name}'.witness"
            )
        : null),
        ruleOwned: (members.Claimed.TryGetValue(key: "ruleOwned", value: out var ruleOwned) &&
            RequireBool(context: $"state row '{members.Name}'.ruleOwned", element: ruleOwned)),
        follows: (members.Claimed.TryGetValue(
            key: "follows",
            value: out var follows
        )
        ? ReadNested<WorldStateFollow>(
                element: follows,
                options: options,
                context: $"state row '{members.Name}'.follows"
            )
        : null)
    );
    /// <inheritdoc/>
    protected override bool DeclaresDrawSite(RowMembers members) => members.Claimed.ContainsKey(key: "field");
    /// <inheritdoc/>
    protected override IReadOnlyList<SchemaClaimedMember> SchemaClaimedMembers(Func<Type, JsonNode> exportType) => [
        new(Name: "ruleOwned", Schema: new JsonObject { ["type"] = "boolean" }),
        new(
            Name: "gatesDrive",
            Schema: new JsonObject { ["type"] = "boolean" }
        ),
        new(
            Name: "field",
            Schema: exportType(typeof(WorldStateFieldTrait))
        ),
        new(
            Name: "verdict",
            Schema: exportType(typeof(WorldVerdictTrait))
        ),
        new(
            Name: "witness",
            Schema: exportType(typeof(CellName))
        ),
        new(
            Name: "follows",
            Schema: exportType(typeof(WorldStateFollow))
        ),
    ];
    /// <inheritdoc/>
    protected override void Validate(RowMembers members) {
        if (
            (members.Cycle is not null) &&
            members.Claimed.ContainsKey(key: "field")
        ) {
            throw new JsonException(message: $"state row '{members.Name}' declares both 'cycle' and 'field' — a physical-field row's cells are the field's.");
        }
    }
    /// <inheritdoc/>
    protected override void WriteFlags(Utf8JsonWriter writer, WorldStateRow row) {
        if (row.RuleOwned) { writer.WriteBoolean(propertyName: "ruleOwned", value: true); }
        if (row.GatesDrive) {
            writer.WriteBoolean(
                propertyName: "gatesDrive",
                value: true
            );
        }
    }
    /// <inheritdoc/>
    protected override void WriteTraits(Utf8JsonWriter writer, WorldStateRow row, JsonSerializerOptions options) {
        if (row.Field is { } fieldTrait) {
            WriteNested(
                options: options,
                propertyName: "field",
                value: fieldTrait,
                writer: writer
            );
        }

        if (row.Verdict is { } verdictTrait) {
            WriteNested(
                options: options,
                propertyName: "verdict",
                value: verdictTrait,
                writer: writer
            );
        }

        if (row.Witness is { } witness) {
            writer.WriteString(
                propertyName: "witness",
                value: witness.Value
            );
        }

        if (row.Follows is { } follows) {
            WriteNested(
                options: options,
                propertyName: "follows",
                value: follows,
                writer: writer
            );
        }
    }
}

/// <summary>One participant-specific input-hold override, authored shape — see
/// <see cref="WorldInputHoldAuthoring"/>. Mirrors <see cref="WorldInputHoldParticipant"/> field for field except
/// <see cref="Seconds"/> in place of the compiled <see cref="WorldInputHoldParticipant.Ticks"/>.</summary>
public sealed record WorldInputHoldParticipantAuthoring(int BodyIndex, float Seconds, bool Equalized);
/// <summary>
/// <see cref="WorldInputHoldSettings"/>'s authored shape — <c>ceilingSeconds</c>/<c>lowerAfterSeconds</c>/
/// <c>defaultSeconds</c> and each participant's own <c>seconds</c>, never the <c>*Ticks</c> fields the runtime
/// actually consumes. The shape <see cref="WorldDefinition.InputHold"/> itself stores — ordinary strict-parsed STJ,
/// no custom converter: compiling to ticks needs a simulation rate, and a JSON converter mid-parse of the whole
/// document has no reliable way to see a sibling section (the rate) that has not necessarily parsed yet. Compiling
/// is deferred instead to <see cref="Compile"/>, called by <see cref="WorldDefinition.CompiledInputHold"/> once the
/// full document (and so its <see cref="WorldDefinition.SimulationRateHz"/>) exists.
/// </summary>
public sealed record WorldInputHoldAuthoring(
    float CeilingSeconds,
    float LowerAfterSeconds,
    float DefaultSeconds,
    bool EqualizeByDefault,
    IReadOnlyList<WorldInputHoldParticipantAuthoring> Participants
) {
    /// <summary>Gets the inert input-hold policy — a minimal positive ceiling and lower-after (1/240 s, a plain
    /// duration constant small enough to read as "no hold" yet positive at every legal rate — the engine holds no
    /// default rate to derive it from), zero default hold, no equalization, no participants.</summary>
    public static WorldInputHoldAuthoring Absent { get; } = new(
        CeilingSeconds: (1f / 240f),
        DefaultSeconds: 0f,
        EqualizeByDefault: false,
        LowerAfterSeconds: (1f / 240f),
        Participants: []
    );

    /// <summary>Compiles this authored (seconds) row to its compiled (ticks) shape at <paramref name="ratePerSecond"/>
    /// — the inverse of <see cref="WorldInputHoldSettings.ToAuthoring"/>. Every checked-in world authors durations
    /// that divide the rate they are authored against exactly, so this round-trips exactly for everything this
    /// codebase ships today (see <see cref="WorldSimulationTickConversion.SecondsFromTicks"/>'s remarks for the one
    /// narrow exception, reachable only through the addon-mutation ABI's raw ticks).</summary>
    /// <param name="ratePerSecond">The simulation rate (Hz) this row compiles against — a world's own
    /// <see cref="WorldDefinition.SimulationRateHz"/>.</param>
    public WorldInputHoldSettings Compile(uint ratePerSecond) {
        var participants = new WorldInputHoldParticipant[Participants.Count];

        for (var index = 0; (index < participants.Length); index++) {
            var participant = Participants[index];

            participants[index] = new WorldInputHoldParticipant(
                BodyIndex: participant.BodyIndex,
                Ticks: checked((int)WorldSimulationTickConversion.DurationTicks(
                    seconds: participant.Seconds,
                    ratePerSecond: ratePerSecond
                )),
                Equalized: participant.Equalized
            );
        }

        return new WorldInputHoldSettings(
            CeilingTicks: checked((int)WorldSimulationTickConversion.DurationTicks(
                seconds: CeilingSeconds,
                ratePerSecond: ratePerSecond
            )),
            LowerAfterTicks: checked((int)WorldSimulationTickConversion.DurationTicks(
                seconds: LowerAfterSeconds,
                ratePerSecond: ratePerSecond
            )),
            DefaultTicks: checked((int)WorldSimulationTickConversion.DurationTicks(
                seconds: DefaultSeconds,
                ratePerSecond: ratePerSecond
            )),
            EqualizeByDefault: EqualizeByDefault,
            Participants: participants
        );
    }
}

/// <summary>
/// The shared shape behind every enum this document graph reads/writes as an explicit lowercase token rather than
/// the context's camelCase enum policy: a <c>Read</c> that parses via <paramref name="tokens"/>'s owning vocabulary
/// and refuses by name, and a <c>Write</c> that prints through the same map, so nothing that reads or prints a
/// value disagrees with the document. A closed subclass names the vocabulary's parse/print pair, its tokens and the
/// field name a refusal names; the context registers it by type.
/// </summary>
internal abstract class TokenEnumJsonConverter<T>(string fieldName, IReadOnlyList<string> tokens, Func<string?, T?> parse, Func<T, string> print) : JsonConverter<T>, IJsonSchemaStringConverter where T : struct {
    /// <inheritdoc/>
    public IReadOnlyList<string>? SchemaTokens { get; } = tokens;

    private string DescribeTokens() {
        var quoted = SchemaTokens!.Select(selector: static token => $"'{token}'").ToArray();

        return (quoted.Length switch {
            1 => quoted[0],
            2 => $"{quoted[0]} or {quoted[1]}",
            _ => $"{string.Join(
            separator: ", ",
            values: quoted[..^1]
        )}, or {quoted[^1]}",
        });
    }

    /// <inheritdoc/>
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        var token = reader.GetString();

        return (parse(token) ?? throw new JsonException(message: $"{fieldName} '{token}' must be {DescribeTokens()}."));
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value: print(value));
}
/// <summary>
/// Reads and writes a <see cref="WorldBackendPreference"/> as an explicit lowercase token (<c>auto</c> / <c>directx</c>
/// / <c>vulkan</c>), which would otherwise emit <c>directX</c> — a spelling no one types and gratuitously divergent
/// from World's token style. The <c>--backend</c> boot flag, the <c>host.backendRow</c> resolver and the
/// <c>world.host</c> read-back all speak the same map.
/// </summary>
internal sealed class WorldBackendPreferenceJsonConverter() : TokenEnumJsonConverter<WorldBackendPreference>(
    fieldName: "backend",
    parse: static token => WorldBackendTokens.Parse(token: token),
    print: static value => WorldBackendTokens.Token(backend: value),
    tokens: [WorldBackendTokens.Auto, WorldBackendTokens.DirectX, WorldBackendTokens.Vulkan]
);
/// <summary>
/// Reads and writes the two authorable surface formats, <see cref="GpuPixelFormat.R8G8B8A8Unorm"/> and
/// <see cref="GpuPixelFormat.B8G8R8A8Unorm"/>, as explicit tokens (<c>r8g8b8a8</c> / <c>b8g8r8a8</c>), which would
/// otherwise emit the unreadable <c>r8G8B8A8Unorm</c>. Any other member is rejected at read, and the validator rejects
/// one set another way. The <c>world.host</c> read-back prints through the same map.
/// </summary>
internal sealed class SurfaceFormatJsonConverter() : TokenEnumJsonConverter<GpuPixelFormat>(
    fieldName: "surfaceFormat",
    parse: static token => WorldHostTokens.ParseSurfaceFormat(token: token),
    print: static value => WorldHostTokens.SurfaceFormatToken(format: value),
    tokens: [WorldHostTokens.SurfaceFormatRgba, WorldHostTokens.SurfaceFormatBgra]
);
/// <summary>
/// Reads and writes a <see cref="WorldDestinationDurability"/> as the lowercase token
/// <c>Puck.World.WorldInstanceHost</c>'s <c>world.transfer</c> verb already speaks (<c>ephemeral</c> /
/// <c>persisted</c>), so an authored destination row and the console grammar its diegetic trigger drives never
/// disagree on spelling. See <see cref="WorldDestinationTokens"/>.
/// </summary>
internal sealed class WorldDestinationDurabilityJsonConverter() : TokenEnumJsonConverter<WorldDestinationDurability>(
    fieldName: "destination durability",
    parse: static token => WorldDestinationTokens.ParseDurability(token: token),
    print: static value => WorldDestinationTokens.DurabilityToken(durability: value),
    tokens: [WorldDestinationTokens.DurabilityEphemeral, WorldDestinationTokens.DurabilityPersisted]
);
/// <summary>
/// Reads and writes a <see cref="WorldPortalTravel"/> as the lowercase token <c>world.transfer</c>'s <c>party</c>
/// slot argument already speaks (<c>party</c> / <c>body</c>). See <see cref="WorldDestinationTokens"/>.
/// </summary>
internal sealed class WorldPortalTravelJsonConverter() : TokenEnumJsonConverter<WorldPortalTravel>(
    fieldName: "portal travel",
    parse: static token => WorldDestinationTokens.ParseTravel(token: token),
    print: static value => WorldDestinationTokens.TravelToken(travel: value),
    tokens: [WorldDestinationTokens.TravelParty, WorldDestinationTokens.TravelBody]
);
/// <summary>
/// Reads and writes a <see cref="WorldPortalArrival"/> as the lowercase token <c>spawn</c>/<c>mapped</c>, mirroring
/// <see cref="WorldPortalTravelJsonConverter"/>. See <see cref="WorldDestinationTokens"/>.
/// </summary>
internal sealed class WorldPortalArrivalJsonConverter() : TokenEnumJsonConverter<WorldPortalArrival>(
    fieldName: "portal arrival",
    parse: static token => WorldDestinationTokens.ParseArrival(token: token),
    print: static value => WorldDestinationTokens.ArrivalToken(arrival: value),
    tokens: [WorldDestinationTokens.ArrivalSpawn, WorldDestinationTokens.ArrivalMapped]
);
/// <summary>
/// Reads and writes a <see cref="WorldDestinationScope"/> as the lowercase token docs/architecture/worlds.md's "Durability,
/// scope and generation" names (<c>user</c> / <c>group</c> / <c>global</c>), mirroring
/// <see cref="WorldDestinationDurabilityJsonConverter"/>. See <see cref="WorldDestinationTokens"/>.
/// </summary>
internal sealed class WorldDestinationScopeJsonConverter() : TokenEnumJsonConverter<WorldDestinationScope>(
    fieldName: "destination scope",
    parse: static token => WorldDestinationTokens.ParseScope(token: token),
    print: static value => WorldDestinationTokens.ScopeToken(scope: value),
    tokens: [WorldDestinationTokens.ScopeUser, WorldDestinationTokens.ScopeGroup, WorldDestinationTokens.ScopeGlobal]
);
/// <summary>
/// Reads and writes a <see cref="GrantSubject"/> as the same compact token <c>world.grant</c> takes — <c>all</c>,
/// <c>composition</c>, <c>body:&lt;n&gt;</c>, <c>screen:&lt;n&gt;</c>, <c>section:&lt;name&gt;</c>, <c>state:&lt;name&gt;</c>,
/// <c>creation:&lt;id&gt;</c>, <c>placement:&lt;id&gt;</c> — rather than
/// this context's member policies, which would emit a raw <c>{"kind":0,"value":5,"id":null}</c> object and a bare
/// numeric <see cref="WorldSection"/> ordinal for a section subject (opaque without the enum's declaration order open
/// beside it). Parsing rides <see cref="GrantSubject.TryParse"/> — the identical grammar the console
/// itself grants through — so a document-sourced subject can only ever be the same canonical shape a live grant uses;
/// there is no way to author the denormalized encoding a raw-object shape would have permitted (a stray non-zero
/// <c>Value</c>/<c>Id</c> the wildcard or section kinds never carry), which is exactly what would have seated a
/// phantom grant a HashSet/dictionary lookup can never match. Writing rides <see cref="GrantSubject.Describe"/> — the
/// same label the console's own accept/reject lines print, so a saved document and a printed line never disagree on
/// spelling.
/// </summary>
internal sealed class GrantSubjectJsonConverter : TryParseStringJsonConverter<GrantSubject> {
    /// <inheritdoc/>
    protected override string ToValue(GrantSubject value) => value.Describe();
    /// <inheritdoc/>
    protected override bool TryParse(string? candidate, out GrantSubject value, out string reason) {
        if (
            (candidate is not null) &&
            GrantSubject.TryParse(
            subject: out value,
            token: candidate
        )
        ) {
            reason = string.Empty;

            return true;
        }

        value = default;
        reason = "must be 'all', 'composition', 'history', 'body:<n>', 'screen:<n>', 'screen:<name>', 'section:<name>', 'state:<name>', 'region:<name>', 'seat:<n>', 'creation:<id>', 'placement:<id>', 'adjacency:<name>', or 'machine:<name>'";

        return false;
    }
}
/// <summary>
/// Reads and writes a <see cref="Principal"/> as its <see cref="Principal.Describe"/> label —
/// <c>seat1</c>..<c>seat4</c>, <c>console</c>, <c>world</c>, <c>addon:&lt;name&gt;</c>, <c>peer:&lt;n&gt;:&lt;generation&gt;</c> —
/// rather than this context's member policies, which would emit a raw field object. Parsing rides
/// <see cref="PrincipalTokens.TryParse"/>, the identical grammar the console parses through, so a document-sourced
/// principal can only ever be the same canonical shape a live one uses.
/// </summary>
internal sealed class PrincipalJsonConverter : TryParseStringJsonConverter<Principal> {
    /// <inheritdoc/>
    protected override string ToValue(Principal value) => value.Describe();
    /// <inheritdoc/>
    protected override bool TryParse(string? candidate, out Principal value, out string reason) {
        if (
            (candidate is not null) &&
            PrincipalTokens.TryParse(
            principal: out value,
            token: candidate
        )
        ) {
            reason = string.Empty;

            return true;
        }

        value = default;
        reason = $"must be one of {PrincipalTokens.Grammar}";

        return false;
    }
}
/// <summary>
/// Reads and writes a <see cref="Grantee"/> — a <see cref="WorldGrant.Grantee"/> row's holder — as its
/// <see cref="Grantee.Describe"/> label: a principal's own label, <c>group:&lt;id&gt;</c>, or <c>document:&lt;id&gt;</c>.
/// Parsing rides <see cref="Grantee.TryParse"/>, the grammar <c>world.grant</c> parses through.
/// </summary>
internal sealed class GranteeJsonConverter : TryParseStringJsonConverter<Grantee> {
    /// <inheritdoc/>
    protected override string ToValue(Grantee value) => value.Describe();
    /// <inheritdoc/>
    protected override bool TryParse(string? candidate, out Grantee value, out string reason) {
        if (
            (candidate is not null) &&
            Grantee.TryParse(
            grantee: out value,
            token: candidate
        )
        ) {
            reason = string.Empty;

            return true;
        }

        value = default;
        reason = $"must be one of {Grantee.TokenGrammar}";

        return false;
    }
}
/// <summary>
/// Bridges an embedded <see cref="Puck.World.Authoring.CreationDocument"/> (a <see cref="WorldPrototype.Document"/>) through
/// the creation contract's own serializer shape (<see cref="Puck.Assets.Documents.DocumentJsonOptions.Shared"/> — member
/// order, string enums, and the Vector2/Vector3/Quaternion array converters) instead of this context's
/// policies, so the inline-canonical embed carries exactly the member vocabulary
/// <see cref="Puck.World.Authoring.CreationCanonicalizer"/> hashes. Formatting (indent/newlines) rides the outer canonical
/// writer, which is deterministic — the ouroboros round-trip covers the composition.
/// </summary>
internal sealed class CreationDocumentJsonConverter : JsonConverter<Puck.World.Authoring.CreationDocument>, IJsonSchemaGraphConverter {
    // Document doctrine for this whole family (see CreationDocument's own remarks) declares every optional member
    // nullable and every nullable member optional; the exporter's own "required" computation only reads a
    // constructor parameter's DEFAULT VALUE, blind to that convention, so a nullable positional-record parameter
    // authored without "= null" (the common case here — the null IS the documented default) still lands in
    // "required". Corrected once, generically, against the record's own primary constructor rather than by chasing
    // every such parameter's declaration by hand.
    private static JsonNode DropNullableMembersFromRequired(JsonSchemaExporterContext context, JsonNode node) {
        if (
            (node is JsonObject obj) &&
            (obj["required"] is JsonArray required) &&
            (required.Count > 0) &&
            (context.TypeInfo.Type.GetConstructors() is [{ } constructor, ..])
        ) {
            var nullabilityContext = new NullabilityInfoContext();
            var nullableNames = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

            foreach (var parameter in constructor.GetParameters()) {
                if (
                    (parameter.Name is { } name) &&
                    IsNullableParameter(
                    context: nullabilityContext,
                    parameter: parameter
                )
                ) {
                    nullableNames.Add(item: name);
                }
            }

            var kept = new JsonArray();

            foreach (var entry in required) {
                if (!((entry is JsonValue entryValue) && entryValue.TryGetValue<string>(value: out var entryName) && nullableNames.Contains(item: entryName))) {
                    kept.Add(item: entry?.DeepClone());
                }
            }

            if (kept.Count > 0) {
                obj["required"] = kept;
            } else {
                obj.Remove(propertyName: "required");
            }
        }

        return node;
    }
    private static bool IsNullableParameter(ParameterInfo parameter, NullabilityInfoContext context) =>
        ((Nullable.GetUnderlyingType(nullableType: parameter.ParameterType) is not null) ||
        (!parameter.ParameterType.IsValueType && (context.Create(parameterInfo: parameter).WriteState == NullabilityState.Nullable)));

    // The exporter requires an explicit TypeInfoResolver on the options it walks; DocumentJsonOptions.Shared relies on
    // STJ's implicit reflection default instead (attached lazily on first (de)serialize, never by the exporter), so the
    // schema reads a resolver-bearing copy rather than mutating the shared, possibly frozen singleton.
    private static readonly Lazy<JsonSerializerOptions> SchemaOptionsHolder = new(valueFactory: static () => new JsonSerializerOptions(options: Puck.Assets.Documents.DocumentJsonOptions.Shared) {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    });

    /// <inheritdoc/>
    public JsonSerializerOptions SchemaOptions => SchemaOptionsHolder.Value;
    /// <inheritdoc/>
    public Type SchemaType => typeof(Puck.World.Authoring.CreationDocument);
    /// <inheritdoc/>
    public string SchemaId => Puck.World.Authoring.CreationDocument.CurrentSchema;

    /// <inheritdoc/>
    public JsonObject BuildSchema(Func<Type, JsonNode> exportType) => WorldSchema.ExportGraph(graph: this);
    /// <inheritdoc/>
    // The shared Vector2/Vector3/Quaternion array converters hide their shape from the exporter, so a permissive node of
    // one of those types is its fixed-arity number array.
    public JsonNode PrepareSchemaNode(JsonSchemaExporterContext context, JsonNode node) => DropNullableMembersFromRequired(
        context: context,
        node: (((node is JsonValue value) && value.TryGetValue<bool>(value: out var permissive) && permissive)
            ? ((context.TypeInfo.Type == typeof(Vector2))
                ? Puck.Assets.Documents.FixedArityNumberArraySchema.Build(arity: 2)
                : ((context.TypeInfo.Type == typeof(Vector3))
                    ? Puck.Assets.Documents.FixedArityNumberArraySchema.Build(arity: 3)
                    : ((context.TypeInfo.Type == typeof(Quaternion))
                        ? Puck.Assets.Documents.FixedArityNumberArraySchema.Build(arity: 4)
                        : node)))
            : node)
    );
    /// <inheritdoc/>
    public override Puck.World.Authoring.CreationDocument? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        Puck.World.Authoring.CreationDocumentJson.Read(reader: ref reader);
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, Puck.World.Authoring.CreationDocument value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(
            writer: writer,
            value: value,
            options: Puck.World.Authoring.CreationJsonContext.Document.Options
        );
}

/// <summary>
/// The canonical serializer for the world document — the ouroboros round-trip.
/// The round-trip is an observed property, not an acceptance criterion.
/// <see cref="Save"/> emits a stable canonical
/// form (member order = record declaration order, invariant number formatting, no incidental whitespace drift): UTF-8
/// with no BOM, LF newlines, two-space indentation, and exactly one trailing newline at EOF, so a load→save reproduces
/// the file byte-for-byte and world files stay diffable and git-friendly.
/// </summary>
public static partial class WorldDefinitionSerialization {
    // The document root's member carrying WorldDefinition.Schema.
    private const string SchemaMemberName = "schema";

    /// <summary>Deserializes and validates a definition from its canonical UTF-8 JSON bytes — the inverse
    /// of <see cref="Serialize"/> for an in-memory round-trip (the replay recording's rehydration path). The bytes
    /// ride a file a user can hand-edit or truncate, so every malformed, incomplete, or invalid document arrives as
    /// one <see cref="InvalidDataException"/> the caller reports rather than an escaping parse fault.</summary>
    /// <param name="utf8Json">The canonical UTF-8 JSON bytes.</param>
    /// <param name="documentDirectory">The directory the document's relative paths resolve beside
    /// (<see cref="WorldDefinition.DocumentDirectory"/>) when the caller knows the file it came from, or
    /// <see langword="null"/> for a document with none.</param>
    /// <returns>The deserialized, validated definition.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Json"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidDataException">The bytes are not a valid <c>puck.world.definition.v1</c> document.</exception>
    public static WorldDefinition Deserialize(byte[] utf8Json, string? documentDirectory = null) {
        ArgumentNullException.ThrowIfNull(argument: utf8Json);

        try {
            var definition = ParseEmbedded(documentDirectory: documentDirectory, utf8Json: utf8Json);

            // An embedded document already crossed a boundary that proved its cross-document claims (a boot load,
            // replay recording, identity issue, or authority projection). This storage-free rehydration cannot
            // reproduce that proof, so it validates every fact owned by the document while retaining the authored
            // claim. Live file loads remain the boundary that must resolve and prove the neighbour.
            if (!WorldDefinitionValidator.TryValidateLocally(
                definition: definition,
                reason: out var reason
            )) {
                throw new InvalidOperationException(message: reason);
            }

            return definition;
        } catch (Exception exception) when (WorldJsonPayload.IsParseFailure(exception: exception)) {
            throw InvalidEmbedded(exception: exception);
        }
    }
    /// <summary>Writes a definition to <paramref name="path"/> in canonical form (the <c>world.save</c> path), through
    /// <see cref="Puck.Confinement.AtomicFile.WriteAllBytesDurably"/>, so a failed write leaves the previous file complete
    /// and a save that returns is on stable storage.</summary>
    /// <param name="definition">The definition to write.</param>
    /// <param name="path">The destination file path.</param>
    /// <returns>The number of bytes written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/> or empty.</exception>
    public static long Save(WorldDefinition definition, string path) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentException.ThrowIfNullOrEmpty(argument: path);

        var bytes = SerializeBeside(definition: definition, path: path);

        Puck.Confinement.AtomicFile.WriteAllBytesDurably(
            bytes: bytes,
            path: path
        );

        return bytes.LongLength;
    }
    /// <summary>Writes a definition to <paramref name="path"/>, preserving the derivation of the file it overwrites:
    /// when that file exists and names a <c>basis</c> and/or <c>imports</c>, the write is the delta whose merge over
    /// the composed basis-plus-imports stack reproduces <paramref name="definition"/> exactly
    /// (<see cref="WorldDocumentBasis.Diff"/>, with the preserved <c>basis</c>/<c>imports</c> members first), so a
    /// derived or composed world's save stays derived. The computed delta is proved by re-merging before anything is
    /// written; a delta that cannot reproduce the document — or a stack that cannot be peeked or composed —
    /// degrades to the flat <see cref="Save"/> with <paramref name="note"/> naming why. A target file that does not
    /// exist, or declares neither, is the ordinary flat save. Either write goes through
    /// <see cref="Puck.Confinement.AtomicFile.WriteAllBytesDurably"/>, so a failed write leaves the previous file complete
    /// and a save that returns is on stable storage.</summary>
    /// <param name="definition">The definition to write.</param>
    /// <param name="path">The destination file path — also the file whose derivation is preserved.</param>
    /// <param name="basisPath">The absolute basis path the write preserved, or <see langword="null"/> when the
    /// target declares none or the save degraded to flat.</param>
    /// <param name="imports">The absolute import paths the write preserved, in authored order, or empty when the
    /// target declares none or the save degraded to flat.</param>
    /// <param name="note">The one-line reason a derived target degraded to a flat save, or empty.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint used when recomposing the preserved derivation.</param>
    /// <param name="catalog">The selected host machine catalog used for provider rewriting and validation, or null for structural composition.</param>
    /// <returns>The number of bytes written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/> or empty.</exception>
    public static long SavePreservingBasis(WorldDefinition definition, string path, out string? basisPath, out IReadOnlyList<string> imports, out string note, string catalogFingerprint = "", IMachineValidationCatalog? catalog = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentException.ThrowIfNullOrEmpty(argument: path);

        basisPath = null;
        imports = [];
        note = string.Empty;

        if (!File.Exists(path: path)) {
            return Save(
                definition: definition,
                path: path
            );
        }

        if (!WorldDefinitionFileSource.TryPeekBasis(
            basisPath: out var peekedBasis,
            path: path,
            reason: out var peekBasisReason
        )) {
            note = $"saved flat: {peekBasisReason}";

            return Save(
                definition: definition,
                path: path
            );
        }

        if (!WorldDefinitionFileSource.TryPeekImports(
            imports: out var peekedImports,
            path: path,
            reason: out var peekImportsReason
        )) {
            note = $"saved flat: {peekImportsReason}";

            return Save(
                definition: definition,
                path: path
            );
        }

        if (
            (peekedBasis is null) &&
            (peekedImports.Count == 0)
        ) {
            return Save(
                definition: definition,
                path: path
            );
        }

        if (!WorldDefinitionFileSource.TryComposeStackTree(
            catalog: catalog,
            catalogFingerprint: catalogFingerprint,
            path: path,
            reason: out var composeReason,
            stack: out var stackTree
        )) {
            note = $"saved flat: {composeReason}";

            return Save(
                definition: definition,
                path: path
            );
        }

        // The target is canonical, so it is diffed against the stack's own canonical form: a row the save left alone
        // then spells identically on both sides and stays out of the delta, instead of being restated with every
        // member the canonical form writes out (which would also restate an imported module's private rows in the
        // host, where the composer refuses them).
        var targetBytes = SerializeBeside(definition: definition, path: path);
        var target = ((JsonObject)JsonNode.Parse(utf8Json: targetBytes)!);
        var delta = WorldDocumentBasis.Diff(
            basis: (CanonicalTree(tree: stackTree!) ?? stackTree!),
            target: target
        );

        WorldSeatSpawnComposition.KeepRestatement(
            delta: delta,
            target: target,
            written: (WorldDefinitionFileSource.ParseJson(bytes: File.ReadAllBytes(path: path)) as JsonObject)
        );

        // `basis`/`imports` lead the written document so a reader knows it is composed before reading anything
        // else. Each is written as the document name relative to the target, with forward slashes (WorldDocumentName)
        // — portable across the checked-in assets and a copied state directory alike.
        var targetDirectory = (Path.GetDirectoryName(path: Path.GetFullPath(path: path)) ?? ".");
        var output = new JsonObject();

        if (peekedBasis is { } basis) {
            output[propertyName: WorldDocumentBasis.BasisMemberName] = WorldDocumentName.OfDocumentFile(path: Puck.Abstractions.PuckPaths.Relative(
                path: basis,
                relativeTo: targetDirectory
            ));
        }

        if (peekedImports.Count > 0) {
            var importsArray = new JsonArray();

            foreach (var (importPath, alias) in peekedImports) {
                var entry = new JsonObject {
                    [propertyName: WorldImport.DocumentMemberName] = WorldDocumentName.OfDocumentFile(path: Puck.Abstractions.PuckPaths.Relative(
                    path: importPath,
                    relativeTo: targetDirectory
                )),
                };

                if (alias is not null) {
                    entry[propertyName: WorldImport.AsMemberName] = alias;
                }

                importsArray.Add(value: entry);
            }

            output[propertyName: WorldDocumentBasis.ImportsMemberName] = importsArray;
        }

        foreach (var (name, value) in delta) {
            output[propertyName: name] = value?.DeepClone();
        }

        var bytes = CanonicalJsonDocument.Serialize(node: output);

        if (!ComposesTo(
            catalog: catalog,
            catalogFingerprint: catalogFingerprint,
            path: path,
            reason: out var proofReason,
            target: targetBytes,
            written: bytes
        )) {
            note = $"saved flat: the computed delta could not reproduce the document over its basis/imports stack{((proofReason.Length > 0)
                ? $" ({proofReason})"
                : "")}.";

            return Save(
                definition: definition,
                path: path
            );
        }

        Puck.Confinement.AtomicFile.WriteAllBytesDurably(
            bytes: bytes,
            path: path
        );
        basisPath = peekedBasis;
        imports = [.. peekedImports.Select(selector: static import => import.Path)];

        return bytes.LongLength;
    }

    // The canonical form of a composed basis/imports layer, or null when the layer is not a document the model parses
    // on its own. A layer of imports alone carries no schema tag of its own, so the tag is supplied for the parse and
    // left out of the result, where the delta then carries it.
    private static JsonObject? CanonicalTree(JsonObject tree) {
        var candidate = ((JsonObject)tree.DeepClone());
        var tagged = candidate.ContainsKey(propertyName: SchemaMemberName);

        if (!tagged) {
            candidate[propertyName: SchemaMemberName] = WorldDefinition.SchemaVersion;
        }

        if (!WorldDefinitionFileSource.TryParseDocument(
            definition: out var parsed,
            json: candidate.ToJsonString(),
            reason: out _,
            sourceName: "the basis/imports stack"
        )) {
            return null;
        }

        var canonical = ((JsonObject)JsonNode.Parse(utf8Json: Serialize(definition: parsed!))!);

        if (!tagged) {
            _ = canonical.Remove(propertyName: SchemaMemberName);
        }

        return canonical;
    }
    // Proves a delta before it is written, by the path a reload takes: the written bytes compose through the same
    // document source and composer a load uses, which refuses a host naming what an import does not export, and the
    // composition must parse to the target's canonical bytes. The document is compared, not the tree's spelling: the
    // canonical form writes some absent members as an explicit null, which an overlay cannot restate because an
    // overlay's null removes a member.
    private static bool ComposesTo(byte[] written, string path, byte[] target, string catalogFingerprint, IMachineValidationCatalog? catalog, out string reason) {
        if (!WorldDefinitionFileSource.TryComposeChainWithImports(
            catalog: catalog,
            catalogFingerprint: catalogFingerprint,
            composed: out var composed,
            reason: out reason,
            rootBytes: written,
            rootResolvedName: Puck.Abstractions.PuckPaths.Normalize(path: path),
            source: WorldDefinitionFileSource.LocalDocuments
        )) {
            return false;
        }

        if (!WorldDefinitionFileSource.TryParseDocument(
            definition: out var parsed,
            json: (composed ?? []).ToJsonString(),
            reason: out reason,
            sourceName: path
        )) {
            return false;
        }

        reason = string.Empty;

        return Serialize(definition: parsed!).AsSpan().SequenceEqual(other: target);
    }

    /// <summary>Serializes a definition beside a destination, expressing relative asset paths from that directory.</summary>
    /// <param name="definition">The definition, including its original document directory.</param>
    /// <param name="path">The destination document path.</param>
    /// <returns>The canonical UTF-8 bytes with relocated document fields.</returns>
    public static byte[] SerializeBeside(WorldDefinition definition, string path) {
        var bytes = Serialize(definition: definition);

        if (definition.DocumentDirectory is not { } origin) {
            return bytes;
        }

        var target = WorldDocumentPaths.DirectoryOf(documentPath: path);

        if (Puck.Abstractions.PuckPaths.Comparer.Equals(x: origin, y: target)) {
            return bytes;
        }

        var tree = ((JsonObject)JsonNode.Parse(utf8Json: bytes)!);

        WorldDocumentPaths.RelocateDocumentFields(
            module: tree,
            sourceDocumentPath: $"{origin}/{Path.GetFileName(path: path)}",
            targetDocumentPath: Path.GetFullPath(path: path)
        );

        return CanonicalJsonDocument.Serialize(node: tree);
    }
    /// <summary>Serializes a definition to its canonical UTF-8 bytes (no BOM, LF newlines, one trailing newline).</summary>
    /// <param name="definition">The definition to serialize.</param>
    /// <returns>The canonical UTF-8 byte form.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static byte[] Serialize(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return CanonicalJsonDocument.Serialize(
            jsonTypeInfo: WorldJsonContext.Default.WorldDefinition,
            value: definition
        );
    }
    /// <summary>Serializes a definition to its compact canonical UTF-8 bytes: <see cref="Serialize"/>'s document with
    /// no whitespace, the form a compiled world stores and every definition travels on the wire in.</summary>
    /// <param name="definition">The definition to serialize.</param>
    /// <returns>The compact canonical UTF-8 byte form.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static byte[] SerializeCompact(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return CanonicalJsonDocument.SerializeCompact(
            jsonTypeInfo: WorldJsonContext.Default.WorldDefinition,
            value: definition
        );
    }
}
