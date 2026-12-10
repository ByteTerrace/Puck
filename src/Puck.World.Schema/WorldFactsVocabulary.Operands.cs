using System.Globalization;
using Puck.Maths;
using Puck.Commands;
using Puck.Physics.Motion;
using Puck.World.Protocol;
using IRuleOperand = Puck.State.Rules.IRuleOperand;
using OperandFamily = Puck.State.Rules.OperandFamily;
using OperandSite = Puck.State.Rules.OperandSite;
using RuleCompileContext = Puck.State.Rules.RuleCompileContext;
using RuleCompiler = Puck.State.Rules.RuleCompiler;

namespace Puck.World;

public static partial class WorldFactsVocabulary {
    /// <summary>Resolves the same admitted owner spelling for event reads and sweeps.</summary>
    public static WorldInputOwnerReference CompileInputOwner(string text, WorldFactsCompileContext world, string ruleName) => WorldFactsOperandFamily.CompileInputOwner(ruleName: ruleName, text: text, world: world);
    /// <summary>Returns the validated source-normalized mapping of a pointer surface, which a pointer ray or a contact
    /// maps through: a <c>Simulation</c> screen named by its index, or a placement carrying a
    /// <see cref="WorldPointerSurface"/> named by its id, mapped where the placement's resolved frame puts it.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="name">The spelling a refusal quotes.</param>
    /// <param name="ruleName">The rule a refusal names.</param>
    /// <param name="surface">The surface: a screen's index or a placement's id.</param>
    /// <returns>The mapping; the subject a participant must hold <c>Control</c> over to point at it; and its named
    /// regions, or <see langword="null"/> for none.</returns>
    /// <exception cref="RuleException">The surface names no declared <c>Simulation</c> screen or placement carrying a
    /// pointer surface, or it maps no ray.</exception>
    public static (SourceMapping Mapping, GrantSubject Subject, IReadOnlyList<WorldPointerRegion>? Regions) PointerSurfaceOf(WorldDefinition definition, string name, string ruleName, string surface) => WorldFactsOperandFamily.PointerSurfaceOf(definition: definition, name: name, ruleName: ruleName, surface: surface);

    private sealed class WorldFactsOperandFamily : OperandFamily {
        private const string BoardCellOfPrefix = "$board:cellOf:";
        private const string BoardEngagedPrefix = "$board:engaged:";
        private const string BoardPointerPrefix = "$board:pointer:";
        private const string BoardSidePrefix = "$board:side:";

        public override IReadOnlyList<string> Spellings { get; } = [
            "$inputMatch:<owner>:<pattern>",
            "$inputMatchFirst:<owner>:<pattern>",
            "$inputMatchLast:<owner>:<pattern>",
            "$inputMatchFirstTime:<owner>:<pattern>",
            "$inputMatchLastTime:<owner>:<pattern>",
            "$inputMatchFirstTick:<owner>:<pattern>",
            "$inputMatchLastTick:<owner>:<pattern>",
            "$inputEdge:<owner>:<channel>:<kind>:<occurrence>",
            "$inputTime:<owner>:<channel>:<kind>:<occurrence>",
            "$inputAge:<owner>:<channel>:<kind>:<occurrence>",
            "$inputValue:<owner>:<channel>:<kind>:<occurrence>",
            "$inputTick:<owner>:<channel>:<kind>:<occurrence>",
            "$inputHeldSince:<owner>:<channel>",
            "$inputHeldPress:<owner>:<channel>",
            WorldRuleFacts.Population,
            WorldRuleFacts.PhysicsQuiescent,
            $"{WorldRuleFacts.PhysicsQuiescent}:<placementRow|scope>",
            $"{WorldRuleFacts.RegionPrefix}<placementId>",
            $"{WorldRuleFacts.InfluencePrefix}<channel>:<placementId>",
            $"{WorldRuleFacts.MachinePrefix}<screen>:<address>",
            $"{WorldRuleFacts.ArgMaxPrefix}<row>",
            $"{WorldRuleFacts.ArgMinPrefix}<row>",
            $"{WorldRuleFacts.DistancePrefix}<a>:<b>",
            $"{WorldRuleFacts.LineOfSightPrefix}<a>:<b>",
            $"{WorldRuleFacts.UprightPrefix}<bodyRef>",
            $"{WorldRuleFacts.FactPrefix}<bodyRef>:<fact>",
            $"{WorldRuleFacts.BodyPositionPrefix}<bodyRef>:x|y|z",
            $"{WorldRuleFacts.BodyForwardPrefix}<bodyRef>:x|y|z",
            $"{WorldRuleFacts.KinematicsPrefix}<bodyRef>:<witness>",
            $"{WorldRuleFacts.FiredPrefix}<bodyRef>:<channel>:tick|time",
            $"{WorldRuleFacts.NetPrefix}<placementId>:<reading>",
            $"{WorldRuleFacts.EngagedPrefix}<bodyRef>:<screen>",
            $"{WorldRuleFacts.BodyStatePrefix}<bodyRef>:<slot>",
            $"{WorldRuleFacts.IdentityPrefix}<bodyRef>:<fact>",
            $"{WorldRuleFacts.RecordFindPrefix}<bodyRef>:<pool>:<keyField>:<value>[:<field>]",
            $"{WorldRuleFacts.RecordCountPrefix}<bodyRef>:<pool>[:<keyField>:<value>]",
            $"{WorldRuleFacts.RecordFreePrefix}<bodyRef>:<pool>",
            $"{WorldRuleFacts.InGroupPrefix}<bodyRef>:<group>",
            $"{WorldRuleFacts.BodyIndexPrefix}<bodyRef>",
            $"{WorldRuleFacts.NavigationPrefix}<bodyRef>:<facet>",
            $"{WorldRuleFacts.ProducerPrefix}<bodyRef>:held|possessed|down",
            $"{WorldRuleFacts.CarryPrefix}<bodyRef>:carrying|carriedBy",
            $"{WorldRuleFacts.ParkedPrefix}<bodyRef>",
            $"{WorldRuleFacts.LinkPrefix}<adjacencyName>",
            $"{WorldRuleFacts.CurvePointPrefix}<curve>:x|y|z:<distance>",
            $"{WorldRuleFacts.CurveDirectionPrefix}<curve>:x|y|z:<distance>",
            $"{WorldRuleFacts.CurveLengthPrefix}<curve>",
            $"{WorldRuleFacts.CurveStationPrefix}<curve>:<point>",
            $"{WorldRuleFacts.ChannelPrefix}<seat>|<bodyRef>:<channelName>",
            $"{WorldRuleFacts.PointerPrefix}<seat>|any:<screenIndex>|<placement>:x|y|on|press:<channelName>|region:<id>|row:<id>",
            "$contact:each:seat|device|id|phase|x|y",
            $"{WorldRuleFacts.NearestPrefix}<bodyRef>:<row>",
            $"{WorldRuleFacts.TargetPrefix}<bodyRef>:<row>:<range>:<halfAngleDegrees>[:<currentBodyRef>]",
            $"{WorldRuleFacts.RecordPrefix}<bodyRef>:<pool>:<slot>|$each:<field>[:<text>]",
            $"{WorldRuleFacts.ClockPrefix}<music>:phaseError|beat|bar|beatInBar",
            $"{WorldRuleFacts.ClockPrefix}<music>:phaseErrorAt|beatAt|barAt|beatInBarAt:<owner>:<channel>:<kind>:<occurrence>",
            $"{BoardCellOfPrefix}<row>:<bodyRef>",
            "$board:engaged|pointer|side:<row>:<seat>",
            "principal(<bodyRef>)",
        ];

        private static WorldArgBodyOperand ArgBody(string name, StateChannelRef? cell, in OperandSite site, WorldFactsCompileContext world) {
            var ruleName = site.RuleName;

            RuleCompiler.RefuseKeyOnReservedChannel(
                key: cell,
                keyFieldLabel: site.KeyFieldLabel,
                name: name,
                ruleName: ruleName
            );

            const string WhereMarker = ":where:";

            var isMax = name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.ArgMaxPrefix
            );
            var rowAndFilter = name[(isMax
                ? WorldRuleFacts.ArgMaxPrefix.Length
                : WorldRuleFacts.ArgMinPrefix.Length)..];
            var where = rowAndFilter.IndexOf(
                comparisonType: StringComparison.Ordinal,
                value: WhereMarker
            );
            var filterRowName = ((where < 0)
                ? null
                : rowAndFilter[(where + WhereMarker.Length)..]
            );
            var rowName = ((where < 0)
                ? rowAndFilter
                : rowAndFilter[..where]
            );

            if (
                string.IsNullOrEmpty(value: rowName) ||
                ((where >= 0) && string.IsNullOrEmpty(value: filterRowName))
            ) {
                throw new RuleException(
                    detail: $"'{name}' does not spell '{(isMax
                    ? WorldRuleFacts.ArgMaxPrefix
                    : WorldRuleFacts.ArgMinPrefix)}<row>'",
                    refusal: WorldRuleRefusal.SpatialChannelMalformed,
                    ruleName: ruleName
                );
            }

            _ = RuleCompiler.ResolveNumericRow(
                channel: name,
                context: world,
                malformed: WorldRuleRefusal.SpatialChannelMalformed,
                name: rowName,
                requireKeyed: true,
                ruleName: ruleName
            );

            var filterOrdinal = -1;
            StateHandle filterHandle = default;

            if (filterRowName is not null) {
                _ = RuleCompiler.ResolveNumericRow(
                    channel: name,
                    context: world,
                    malformed: WorldRuleRefusal.SpatialChannelMalformed,
                    name: filterRowName,
                    requireKeyed: true,
                    ruleName: ruleName
                );
                filterOrdinal = RuleCompiler.ResolveRowOrdinal(
                    context: world,
                    name: filterRowName
                );
                filterHandle = world.Catalog.Descriptors[filterOrdinal].Handle;
            }

            var rowOrdinal = RuleCompiler.ResolveRowOrdinal(
                context: world,
                name: rowName
            );
            var reduce = (isMax
                ? StateReduceOp.Max
                : StateReduceOp.Min
            );

            return new WorldArgBodyOperand(
                filterOrdinal: filterOrdinal,
                operand: new ArgBodyOperand(
                    filterHandle: filterHandle,
                    filterRow: filterRowName,
                    reduce: reduce,
                    row: rowName,
                    stateHandle: world.Catalog.Descriptors[rowOrdinal].Handle
                ),
                reduce: reduce,
                rowOrdinal: rowOrdinal
            );
        }
        // The declared screen's source-normalized mapping, when its route input is Simulation and the mapping validates,
        // so the tick maps a ray without a refusal left to raise: $pointer: and the $contacts: sweep resolve it here.
        public static SourceMapping SimulationScreenMapping(WorldDefinition definition, int screenIndex, string name, string ruleName) {
            WorldScreen? screen = null;

            foreach (var candidate in definition.ScreenFrames) {
                if (candidate.Index == screenIndex) {
                    screen = candidate;

                    break;
                }
            }

            if (screen is null) {
                throw new RuleException(
                    detail: $"'{name}' names screen {screenIndex}, which the document does not declare",
                    refusal: WorldRuleRefusal.ScreenUnknown,
                    ruleName: ruleName
                );
            }
            if (screen.Route.Input != SourceDestination.Simulation) {
                throw new RuleException(
                    detail: $"'{name}' names screen {screenIndex}, whose route input is not Simulation, so no pointer ray maps through it",
                    refusal: WorldRuleRefusal.PointerMalformed,
                    ruleName: ruleName
                );
            }

            var mapping = WorldScreenMappings.Normalized(screen: screen);

            if (!mapping.TryValidate(refusal: out var refusal)) {
                throw new RuleException(
                    detail: $"'{name}' names screen {screenIndex}, whose row maps no ray: {refusal}",
                    refusal: WorldRuleRefusal.PointerMalformed,
                    ruleName: ruleName
                );
            }

            return mapping;
        }
        // $pointer:<seat>:<surface>:x|y|on|press:<channel>|region:<id>|row:<id> — the seat bounded like $channel's, the
        // surface a declared Simulation screen (by index) or a placement carrying a pointer surface (by id), whose
        // source-normalized mapping validates, so the tick maps a ray without a refusal left to raise.
        private static WorldBodyFactOperand Pointer(string name, string ruleName, WorldFactsCompileContext world) {
            var seats = world.Definition.Population.LocalSeats;
            var parts = name[WorldRuleFacts.PointerPrefix.Length..].Split(separator: ':');
            var pointerFacet = (parts.Length switch {
                3 => parts[2] switch {
                    "x" => PointerFacet.X,
                    "y" => PointerFacet.Y,
                    "on" => PointerFacet.On,
                    _ => ((PointerFacet?)null),
                },
                4 => parts[2] switch {
                    "press" => PointerFacet.Press,
                    "region" => PointerFacet.Region,
                    "row" => PointerFacet.Row,
                    _ => null,
                },
                _ => null,
            });
            // "any" is every participant allowed to point here, seats first and then live sessions; a number is one
            // seat, 1-based.
            var seat = PointerOperand.AnyParticipant;
            var participant = (
                (parts.Length > 0) &&
                ((parts[0] == "any") ||
                (int.TryParse(
                s: parts[0],
                style: NumberStyles.None,
                provider: CultureInfo.InvariantCulture,
                result: out seat
            ) &&
                (seat >= 1) &&
                (seat <= seats)))
            );

            if (
                (pointerFacet is null) ||
                !participant ||
                string.IsNullOrEmpty(value: parts[1])
            ) {
                throw new RuleException(
                    detail: $"'{name}' does not spell '{WorldRuleFacts.PointerPrefix}<seat>|any:<screenIndex>|<placement>:x|y|on|press:<channelName>|region:<id>|row:<id>' with seat in 1..{seats}",
                    refusal: WorldRuleRefusal.PointerMalformed,
                    ruleName: ruleName
                );
            }

            var pressChannel = -1;

            if (pointerFacet == PointerFacet.Press) {
                pressChannel = world.ChannelOrdinal(name: parts[3]);

                if (pressChannel < 0) {
                    throw new RuleException(
                        detail: $"'{name}' names channel '{parts[3]}', which the document does not declare in 'channels[]'",
                        refusal: WorldRuleRefusal.PointerMalformed,
                        ruleName: ruleName
                    );
                }
            }

            var (mapping, subject, regions) = PointerSurfaceOf(definition: world.Definition, name: name, ruleName: ruleName, surface: parts[1]);
            var region = ((pointerFacet is PointerFacet.Region or PointerFacet.Row)
                ? PointerRegionOf(name: name, regionId: parts[3], regions: regions, ruleName: ruleName, surface: parts[1])
                : null);

            var operand = new PointerOperand(
                facet: pointerFacet.Value,
                mapping: mapping,
                pressChannel: pressChannel,
                region: region,
                seat: ((seat == PointerOperand.AnyParticipant)
                    ? PointerOperand.AnyParticipant
                    : (seat - 1)),
                subject: subject
            );

            return BodyFact(
                bodyA: default,
                bodyB: default,
                cost: 1L,
                describe: name,
                reach: WorldDisclosureReach.Bodies,
                read: facet => facet.Read(operand: operand),
                rowOrdinal: -1,
                valueKind: operand.ValueKind,
                world: world
            );
        }
        // The surface a pointer(…) read or a contacts(…) sweep names: a declared Simulation screen by its index, or a
        // placement carrying a pointer surface by its id, mapped where the placement's resolved frame puts it. The mapping
        // is validated here, so the tick maps a ray without a refusal left to raise.
        public static (SourceMapping Mapping, GrantSubject Subject, IReadOnlyList<WorldPointerRegion>? Regions) PointerSurfaceOf(WorldDefinition definition, string name, string ruleName, string surface) {
            if (int.TryParse(s: surface, style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var screenIndex)) {
                var screenMapping = SimulationScreenMapping(definition: definition, name: name, ruleName: ruleName, screenIndex: screenIndex);
                var screen = definition.ScreenFrames.First(predicate: candidate => (candidate.Index == screenIndex));

                return (screenMapping, GrantSubject.Screen(index: screenIndex), screen.Route.Regions);
            }

            var placement = definition.Placements.FirstOrDefault(predicate: candidate => string.Equals(a: candidate?.Id, b: surface, comparisonType: StringComparison.Ordinal));

            if (placement?.Pointer is not { } pointer) {
                throw new RuleException(
                    detail: $"'{name}' names '{surface}', which is neither a declared screen's index nor a placement carrying a pointer surface",
                    refusal: WorldRuleRefusal.PointerMalformed,
                    ruleName: ruleName
                );
            }

            var mapping = pointer.MappingIn(frame: WorldDefinitionRows.ResolvedFrame(definition: definition, placement: placement), placementId: placement.Id);

            if (!mapping.TryValidate(refusal: out var refusal)) {
                throw new RuleException(
                    detail: $"'{name}' names surface '{surface}', which maps no ray: {refusal}",
                    refusal: WorldRuleRefusal.PointerMalformed,
                    ruleName: ruleName
                );
            }

            return (mapping, GrantSubject.Placement(id: placement.Id), pointer.Regions);
        }
        // The named region of a surface a region or row read hit-tests.
        private static WorldPointerRegion PointerRegionOf(IReadOnlyList<WorldPointerRegion>? regions, string regionId, string surface, string name, string ruleName) => (
            regions?.FirstOrDefault(predicate: candidate => string.Equals(a: candidate?.Id, b: regionId, comparisonType: StringComparison.Ordinal)) ??
            throw new RuleException(
                detail: $"'{name}' names region '{regionId}', which surface '{surface}' does not declare",
                refusal: WorldRuleRefusal.PointerMalformed,
                ruleName: ruleName
            )
        );
        private static WorldBodyFactOperand BodyFact(CellKind valueKind, WorldFactsCompileContext world, CompiledBodyRef bodyA, CompiledBodyRef bodyB, int rowOrdinal, long cost, Func<IWorldFacts, Fact> read, string describe, WorldDisclosureReach reach, WorldOperandFact? payload = null) => new(
            bodyA: world.Ordinals(body: in bodyA),
            bodyB: world.Ordinals(body: in bodyB),
            cost: cost,
            describe: describe,
            payload: payload,
            reach: reach,
            read: read,
            rowOrdinal: rowOrdinal,
            valueKind: valueKind
        );
        // Which identity record read a reserved channel spells, or null for none.
        private static IdentityRecordRead? IdentityRecordReadOf(string name) {
            foreach (var (prefix, read) in IdentityRecordPrefixes) {
                if (name.StartsWith(comparisonType: StringComparison.Ordinal, value: prefix)) {
                    return read;
                }
            }
            return null;
        }

        private static readonly (string Prefix, IdentityRecordRead Read)[] IdentityRecordPrefixes = [
            (WorldRuleFacts.RecordPrefix, IdentityRecordRead.Field),
            (WorldRuleFacts.RecordFindPrefix, IdentityRecordRead.Find),
            (WorldRuleFacts.RecordCountPrefix, IdentityRecordRead.Count),
            (WorldRuleFacts.RecordFreePrefix, IdentityRecordRead.Free),
        ];

        // One read of the record store on the identity a body drives under. The pool and its fields live on the
        // identity's own document, which a world's compile cannot read, so they are checked as names here and answer
        // nothing when the store does not hold them. A read that walks the pool's live instances is priced at the fixed
        // bound the record effects use; a field read resolves one slot, and a whole-pool count reads one cell.
        private static WorldBodyFactOperand IdentityRecordFact(string name, IdentityRecordRead read, string ruleName, string[] tokens, WorldFactsCompileContext world) {
            var width = WorldFactsCompileContext.BodyRefTokenWidth(start: 0, tokens: tokens);
            var rest = (tokens.Length - width);
            var (prefix, shape, fits) = read switch {
                IdentityRecordRead.Field => (WorldRuleFacts.RecordPrefix, "<pool>:<slot>:<field>[:<text>]", (rest is 3 or 4)),
                IdentityRecordRead.Find => (WorldRuleFacts.RecordFindPrefix, "<pool>:<keyField>:<value>[:<field>]", (rest is 3 or 4)),
                IdentityRecordRead.Count => (WorldRuleFacts.RecordCountPrefix, "<pool>[:<keyField>:<value>]", (rest is 1 or 3)),
                _ => (WorldRuleFacts.RecordFreePrefix, "<pool>", (rest == 1)),
            };
            var slot = IdentityRecordOperand.EachSlot;
            var pool = default(CellName);
            CellName? field = null;
            CellName? keyField = null;
            string? keyValue = null;
            string? text = null;
            var spelled = (fits && CellName.TryParse(candidate: tokens[width], name: out pool, reason: out _));

            if (spelled && (read == IdentityRecordRead.Field)) {
                var slotToken = tokens[width + 1];

                spelled = ((slotToken is "$each" or "each") || (int.TryParse(s: slotToken, style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out slot) && (slot >= 0))) &&
                    TryName(token: tokens[width + 2], name: out field);
                text = ((rest == 4) ? tokens[width + 3] : null);
            } else if (spelled && (rest >= 3)) {
                keyValue = tokens[width + 2];
                spelled = TryName(token: tokens[width + 1], name: out keyField) && ((rest == 3) || TryName(token: tokens[width + 3], name: out field));
            }
            if (!spelled) {
                throw new RuleException(
                    detail: $"'{name}' does not spell '{prefix}<bodyRef>:{shape}' ({WorldFactsCompileContext.BodyRefVocabulary}, then a pool of the identity's record store, its fields as names, a slot as a non-negative literal or $each, and a match or comparison as a literal)",
                    refusal: WorldRuleRefusal.IdentityRecordReadMalformed,
                    ruleName: ruleName
                );
            }
            if ((read == IdentityRecordRead.Field) && (slot == IdentityRecordOperand.EachSlot)) {
                RuleCompiler.RequireBindingInScope(binding: BoundKey.Each, context: world, ruleName: ruleName, spelled: tokens[width + 1], where: $"'{name}'");
            }

            var body = world.ResolveBodyRef(channel: name, ruleName: ruleName, start: 0, tokens: tokens);
            var operand = new IdentityRecordOperand(body: body, field: field, keyField: keyField, keyValue: keyValue, pool: pool, read: read, slot: slot, text: text);
            var walks = ((read is IdentityRecordRead.Find or IdentityRecordRead.Free) || (keyField is not null));

            return BodyFact(
                bodyA: body,
                bodyB: default,
                cost: (walks ? WorldIdentityRecords.StoreWalkWork : 16L),
                describe: name,
                reach: WorldDisclosureReach.Bodies,
                payload: operand,
                read: facet => facet.Read(operand: operand),
                rowOrdinal: -1,
                valueKind: operand.ValueKind,
                world: world
            );

            static bool TryName(string token, out CellName? name) {
                var parsed = CellName.TryParse(candidate: token, name: out var cellName, reason: out _);

                name = (parsed ? cellName : null);
                return parsed;
            }
        }
        // Whether the principal holding a body is a member of a group. Groups form and change at run time
        // (WorldMutation.FormGroup), so a group the document does not author is a group no one is a member of yet,
        // never a refusal. The read finds the group and walks its roster, both bounded by the groups ceilings.
        private static WorldBodyFactOperand GroupMemberFact(string name, string ruleName, string[] tokens, WorldFactsCompileContext world) {
            var width = WorldFactsCompileContext.BodyRefTokenWidth(start: 0, tokens: tokens);

            if ((tokens.Length != (width + 1)) || !SafeName.TryParse(candidate: tokens[width], name: out var group, reason: out _)) {
                throw new RuleException(
                    detail: $"'{name}' does not spell '{WorldRuleFacts.InGroupPrefix}<bodyRef>:<group>' ({WorldFactsCompileContext.BodyRefVocabulary}, then a group id)",
                    refusal: WorldRuleRefusal.InGroupMalformed,
                    ruleName: ruleName
                );
            }

            var body = world.ResolveBodyRef(channel: name, ruleName: ruleName, start: 0, tokens: tokens);
            var operand = new GroupMemberOperand(body: body, group: group.Value);

            return BodyFact(
                bodyA: body,
                bodyB: default,
                cost: (WorldGroupCapacity.MaxGroups + WorldGroupCapacity.MaxMembersPerGroup),
                describe: name,
                reach: WorldDisclosureReach.Bodies,
                payload: operand,
                read: facet => facet.Read(operand: operand),
                rowOrdinal: -1,
                valueKind: CellKind.Int,
                world: world
            );
        }
        // What one input-history read walks: a pattern its matching program; a read of the event a sweep bound, or of a
        // hold, the one record it names; any other event read the newest-first scan of the retained history.
        private static long InputReadWork(WorldInputOperand input, WorldDefinition definition) {
            var catalog = WorldInputCatalog.For(definition: definition);
            var capacity = (definition.InputHistory ?? new WorldInputHistory()).EventCapacity;

            if (input.Pattern >= 0) {
                return catalog.PatternWork(input.Pattern, capacity);
            }

            return (((input.Occurrence < 0) || (input.Facet is WorldInputFacet.HeldSince or WorldInputFacet.HeldPress))
                ? 1L
                : catalog.HistoryCapacity(ingressCapacity: capacity));
        }
        private static WorldInputOperand CompileInput(ChannelCall call, WorldFactsCompileContext world, string ruleName) {
            var facet = call.Channel switch {
                "inputEdge" => WorldInputFacet.Edge,
                "inputTime" => WorldInputFacet.Time,
                "inputAge" => WorldInputFacet.Age,
                "inputValue" => WorldInputFacet.Value,
                "inputTick" => WorldInputFacet.Tick,
                "inputHeldSince" => WorldInputFacet.HeldSince,
                "inputMatch" => WorldInputFacet.Match,
                "inputMatchFirst" => WorldInputFacet.MatchFirst,
                "inputMatchLast" => WorldInputFacet.MatchLast,
                "inputMatchFirstTime" => WorldInputFacet.MatchFirstTime,
                "inputMatchLastTime" => WorldInputFacet.MatchLastTime,
                "inputMatchFirstTick" => WorldInputFacet.MatchFirstTick,
                "inputMatchLastTick" => WorldInputFacet.MatchLastTick,
                _ => WorldInputFacet.HeldPress,
            };
            var matching = (facet >= WorldInputFacet.Match);
            var held = (matching || (facet is WorldInputFacet.HeldSince or WorldInputFacet.HeldPress));

            RuleException Invalid(string detail) => new(detail: $"{call.Channel}: {detail}", refusal: WorldRuleRefusal.ChannelMalformed, ruleName: ruleName);
            var ownerArguments = (call.Count - (held ? 1 : 3));

            if (ownerArguments < 1) { throw Invalid(detail: (held ? "expected owner and channel" : "expected owner, channel, event kind and occurrence")); }
            var owner = CompileInputOwner(string.Join(separator: ':', values: call.Arguments.Take(count: ownerArguments).Select(selector: static argument => argument.Spelling)), world, ruleName);

            if (matching) { return new(owner, 0, facet, default, 0, CompileInputPattern(call.Text(index: ownerArguments), world, ruleName)); }
            var catalog = WorldInputCatalog.For(definition: world.Definition);

            if (!catalog.TryGetLogicalId(call.Text(index: ownerArguments), out var logical)) { throw Invalid(detail: $"unknown channel '{call.Text(index: ownerArguments)}'"); }
            var kind = WorldInputEventKind.Press;
            var occurrence = 0;

            if (!held) {
                if (!Enum.TryParse(call.Text(index: (ownerArguments + 1)), false, out kind) || !Enum.IsDefined(value: kind)) { throw Invalid(detail: "unknown event kind"); }
                if (call.Text(index: (ownerArguments + 2)) is "each" or "$each") {
                    if ((world.Iteration is not WorldInputIteration iteration) || (iteration.Owner != owner)) { throw Invalid(detail: "each requires inputEvents of the same owner"); }
                    occurrence = -1;
                } else if (!int.TryParse(call.Text(index: (ownerArguments + 2)), NumberStyles.None, CultureInfo.InvariantCulture, out occurrence) || (occurrence < 0) ||
                    (occurrence >= WorldInputCatalog.For(definition: world.Definition).HistoryCapacity(ingressCapacity: (world.Definition.InputHistory ?? new WorldInputHistory()).EventCapacity))) { throw Invalid(detail: "occurrence outside retained capacity"); }
            }
            var shape = catalog.Channels[logical].Shape;

            if (((held || (kind is WorldInputEventKind.Press or WorldInputEventKind.Release)) && (shape != Protocol.ChannelShape.Binary)) ||
                ((kind == WorldInputEventKind.Text) && (shape != Protocol.ChannelShape.Text))) { throw Invalid(detail: $"event kind does not match channel '{call.Text(index: ownerArguments)}' shape {shape}"); }
            return new(owner, logical, facet, kind, occurrence, fixedValue: ((facet == WorldInputFacet.Value) && (shape is Protocol.ChannelShape.Bipolar or Protocol.ChannelShape.Unipolar)));
        }

        public static WorldInputOwnerReference CompileInputOwner(string text, WorldFactsCompileContext world, string ruleName) {
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seat) && (seat >= 1) && (seat <= world.Definition.Population.LocalSeats)) { return new(Principal.Seat(slot: (seat - 1))); }
            var identity = text.Split(':');

            if ((identity.Length == 3) && (identity[0] == "session") &&
                int.TryParse(identity[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal) &&
                int.TryParse(identity[2], NumberStyles.None, CultureInfo.InvariantCulture, out var epoch) && (ordinal >= 0) && (epoch > 0)) {
                return new(Principal.Session(epoch: epoch, ordinal: ordinal));
            }
            if (identity.Length != WorldFactsCompileContext.BodyRefTokenWidth(start: 0, tokens: identity)) { throw new RuleException(WorldRuleRefusal.ChannelMalformed, ruleName, "input owner has an invalid typed reference"); }
            return new(default, world.ResolveBodyRef(channel: "input owner", ruleName: ruleName, start: 0, tokens: identity));
        }
        public static int CompileInputPattern(string name, WorldFactsCompileContext world, string ruleName) {
            var rows = (world.Definition.InputPatterns ?? []);

            for (var index = 0; (index < rows.Count); index++) { if (rows[index].Name == name) { return index; } }
            throw new RuleException(WorldRuleRefusal.ChannelMalformed, ruleName, $"unknown input pattern '{name}'");
        }
        public override bool TryCompile(StateChannelRef reference, StateChannelRef? cell, in OperandSite site, RuleCompileContext context, out IRuleOperand? fact) {
            ArgumentNullException.ThrowIfNull(argument: reference);

            var ruleName = site.RuleName;
            var world = ((WorldFactsCompileContext)context);
            // Every branch below takes its arguments from the call; the spellings are what a refusal quotes.
            var call = reference.Call;
            var key = cell?.Spelling;
            var name = reference.Spelling;

            fact = null;
            if (call is { Channel: "aim" or "aimName" }) {
                RuleCompiler.RefuseKeyOnReservedChannel(cell, site.KeyFieldLabel, name, ruleName);
                fact = WorldAimFacts.Compile(allowText: site.AllowText, names: (call.Channel == "aimName"), ruleName: ruleName, spelling: name, tokens: call.Texts(), world: world);
                return true;
            }
            if (call is { Channel: "principal" }) {
                RuleCompiler.RefuseKeyOnReservedChannel(cell, site.KeyFieldLabel, name, ruleName);
                fact = WorldPrincipalFacts.Compile(allowText: site.AllowText, ruleName: ruleName, spelling: name, tokens: call.Texts(), world: world);
                return true;
            }
            if (call is { Channel: "contact" }) {
                RuleCompiler.RefuseKeyOnReservedChannel(cell, site.KeyFieldLabel, name, ruleName);

                ContactFacet? facet = (call.Count switch {
                    2 => call.Text(index: 1) switch {
                        "seat" => ContactFacet.Seat,
                        "device" => ContactFacet.Device,
                        "id" => ContactFacet.Id,
                        "phase" => ContactFacet.Phase,
                        "x" => ContactFacet.X,
                        "y" => ContactFacet.Y,
                        "side" => ContactFacet.Side,
                        "cell" => ContactFacet.Cell,
                        _ => null,
                    },
                    3 => call.Text(index: 1) switch {
                        "region" => ContactFacet.Region,
                        "row" => ContactFacet.Row,
                        _ => null,
                    },
                    _ => null,
                });

                if ((facet is null) || (call.Text(index: 0) is not ("each" or "$each")) || (world.Iteration is not WorldContactIteration sweep)) {
                    throw new RuleException(WorldRuleRefusal.PointerMalformed, ruleName, $"'{name}' does not spell 'contact(each, seat|device|id|phase|x|y|side|cell|region <id>|row <id>)' inside 'forEach: contacts(<surface>)'");
                }
                // A place on a pointer surface is read through its mapping and regions, a place on a tabletop as its board's cell.
                if ((facet is ContactFacet.X or ContactFacet.Y or ContactFacet.Region or ContactFacet.Row) && (sweep.Board is not null)) {
                    throw new RuleException(WorldRuleRefusal.PointerMalformed, ruleName, $"'{name}' reads a place on a pointer surface, and '{sweep.Surface}' is a tabletop: read 'contact(each, cell)'");
                }
                if ((facet == ContactFacet.Cell) && (sweep.Board is null)) {
                    throw new RuleException(WorldRuleRefusal.PointerMalformed, ruleName, $"'{name}' reads a tabletop's cell, and '{sweep.Surface}' is a pointer surface: read 'contact(each, x|y)'");
                }
                // A chair is a tabletop's: the side read names the chairs of the board the surface's own placement anchors.
                if ((facet == ContactFacet.Side) && ((sweep.Subject.Kind != GrantSubjectKind.Placement) || !WorldTabletopFrame.TryFind(definition: world.Definition, engage: out var engage, placementId: (sweep.Subject.Id ?? string.Empty), surface: out _, topology: out _) || (engage.Seats is not { Count: > 0 }))) {
                    throw new RuleException(WorldRuleRefusal.PointerMalformed, ruleName, $"'{name}' reads which chair touched, so its sweep's surface '{sweep.Surface}' must be a placement whose board facet's engagement authors chairs");
                }

                var contact = new ContactOperand(
                    facet: facet.Value,
                    region: ((facet is ContactFacet.Region or ContactFacet.Row)
                        ? PointerRegionOf(name: name, regionId: call.Text(index: 2), regions: sweep.Regions, ruleName: ruleName, surface: sweep.Surface)
                        : null),
                    sweep: sweep
                );

                fact = BodyFact(contact.ValueKind, world, default, default, -1, 1L, read => read.Read(operand: contact), name, WorldDisclosureReach.Bodies, payload: contact);
                return true;
            }
            if (call is { Channel: WorldStrikes.ReadChannel }) {
                RuleCompiler.RefuseKeyOnReservedChannel(cell, site.KeyFieldLabel, name, ruleName);

                StrikeFacet? facet = (call.Count switch {
                    2 => call.Text(index: 1) switch {
                        "striker" => StrikeFacet.Striker,
                        "struck" => StrikeFacet.Struck,
                        "body" => StrikeFacet.Body,
                        "tick" => StrikeFacet.Tick,
                        "time" => StrikeFacet.Time,
                        "angle" => StrikeFacet.Angle,
                        "speed" => StrikeFacet.Speed,
                        _ => null,
                    },
                    3 => ((call.Text(index: 1) == "name") ? StrikeFacet.Name : null),
                    _ => null,
                });

                if ((facet is null) || (call.Text(index: 0) is not ("each" or "$each")) || (world.Iteration is not WorldStrikeIteration)) {
                    throw new RuleException(WorldRuleRefusal.StrikeMalformed, ruleName, $"'{name}' does not spell 'strike(each, striker|struck|body|tick|time|angle|speed)' or 'strike(each, name, <strike>)' inside 'forEach: strikes()'");
                }
                var strikeName = ((facet == StrikeFacet.Name) ? call.Text(index: 2) : null);

                if ((strikeName is not null) && !WorldStrikes.Declares(definition: world.Definition, name: strikeName)) {
                    throw new RuleException(WorldRuleRefusal.StrikeMalformed, ruleName, $"'{name}' names strike '{strikeName}', which no kit's action starts and no rigid kit flies with");
                }

                var strike = new StrikeOperand(facet: facet.Value, name: strikeName);

                fact = BodyFact(strike.ValueKind, world, default, default, -1, 1L, read => read.Read(operand: strike), name, WorldDisclosureReach.Bodies, payload: strike);
                return true;
            }
            if (call is {
                Channel: "inputEdge" or "inputTime" or "inputAge" or "inputValue" or "inputTick" or "inputHeldSince" or "inputHeldPress" or
                "inputMatch" or "inputMatchFirst" or "inputMatchLast" or "inputMatchFirstTime" or "inputMatchLastTime" or "inputMatchFirstTick" or "inputMatchLastTick"
            }) {
                RuleCompiler.RefuseKeyOnReservedChannel(cell, site.KeyFieldLabel, name, ruleName);
                var input = CompileInput(call: call, ruleName: ruleName, world: world);

                fact = BodyFact(input.ValueKind, world, (input.Owner.Body ?? default), default, -1, InputReadWork(definition: world.Definition, input: input),
                    facet => facet.Read(operand: input), name, WorldDisclosureReach.Bodies, payload: input);
                return true;
            }
            if (string.Equals(
                a: name,
                b: WorldRuleFacts.Population,
                comparisonType: StringComparison.Ordinal
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );
                fact = WorldPopulationOperand.Instance;
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: (WorldRuleFacts.PhysicsQuiescent + ":")
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();
                var row = ((tokens.Length == 2) ? world.FindRow(name: tokens[1]) : null);
                var scope = ((tokens.Length == 2) ? world.Definition.ReplaysRaw?.FirstOrDefault(predicate: scope => (scope.Name == tokens[1])) : null);

                if ((row is not null) && (scope is not null)) {
                    throw new RuleException(detail: $"'{name}' is ambiguous: '{tokens[1]}' names both a state row and a replay scope", refusal: WorldRuleRefusal.SpatialChannelMalformed, ruleName: ruleName);
                }
                if (scope is not null) {
                    fact = new WorldPhysicsQuiescentOperand(bodies: scope.Bodies);

                    return true;
                }

                if ((row is null) || !row.IsKeyed) {
                    throw new RuleException(
                        detail: $"'{name}' requires physics(quiescent, <keyed placement roster row or replay scope>)",
                        refusal: WorldRuleRefusal.SpatialChannelMalformed,
                        ruleName: ruleName
                    );
                }

                var ordinals = world.PlacementOrdinals(row, name, ruleName);

                var operand = PhysicsQuiescentOperand.ForPlacements(placementOrdinals: ordinals);

                fact = BodyFact(
                    bodyA: default,
                    bodyB: default,
                    cost: Math.Max(val1: 1, val2: ordinals.Length),
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: RuleCompiler.ResolveRowOrdinal(context: world, name: row.Name.Value),
                    valueKind: CellKind.Bool,
                    world: world
                );
            } else if (string.Equals(
                a: name,
                b: WorldRuleFacts.PhysicsQuiescent,
                comparisonType: StringComparison.Ordinal
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );
                fact = WorldPhysicsQuiescentOperand.Instance;
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.InfluencePrefix
            )) {
                var parts = call!.Texts();

                if (
                    (parts.Length != 2) ||
                    !CellName.TryParse(
                    candidate: parts[0],
                    name: out _,
                    reason: out _
                ) ||
                    (WorldDefinitionRows.FindPlacement(
                    id: parts[1],
                    placements: world.Definition.Placements
                ) is not { } target)
                ) {
                    throw new RuleException(
                        detail: $"'{name}' must spell '{WorldRuleFacts.InfluencePrefix}<channel>:<placementId>' with a declared placement",
                        refusal: WorldRuleRefusal.SpatialChannelMalformed,
                        ruleName: ruleName
                    );
                }

                Puck.State.Rules.CompiledCellRef? keyFrom = null;

                if (key is not null) {
                    if (target.Deal is null) {
                        throw new RuleException(
                            detail: $"'{name}' accepts a child key only for a deal template",
                            refusal: WorldRuleRefusal.SpatialChannelMalformed,
                            ruleName: ruleName
                        );
                    }
                    if (RuleCompiler.TryResolveDynamicKey(
                        cell: out var dynamicKey,
                        context: context,
                        reference: cell,
                        keyFieldLabel: site.KeyFieldLabel,
                        ruleName: ruleName,
                        verb: site.Verb
                    )) {
                        keyFrom = dynamicKey;
                    } else if (!CellName.TryParse(
                        candidate: key,
                        name: out _,
                        reason: out _
                    )) {
                        throw new RuleException(
                            detail: $"'{name}' has an invalid child key",
                            refusal: WorldRuleRefusal.SpatialChannelMalformed,
                            ruleName: ruleName
                        );
                    }
                }

                fact = new WorldPlacementInfluenceOperand(
                    channel: parts[0],
                    childKey: ((keyFrom is null)
                    ? key
                    : null),
                    keyFrom: keyFrom,
                    placementId: parts[1]
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.RegionPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var placementId = name[WorldRuleFacts.RegionPrefix.Length..];

                if (
                    string.IsNullOrEmpty(value: placementId) ||
                    !world.HasRegion(placementId: placementId)
                ) {
                    throw new RuleException(
                        detail: $"'{name}' names no placement carrying a region facet",
                        refusal: WorldRuleRefusal.RegionUnknown,
                        ruleName: ruleName
                    );
                }

                fact = new WorldRegionOccupancyOperand(placementId: placementId);
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.NetPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var suffix = name[WorldRuleFacts.NetPrefix.Length..];
                var separator = suffix.LastIndexOf(value: ':');

                if ((separator <= 0) || !world.HasNet(placementId: suffix[..separator]) ||
                    !WorldNetVocabulary.TryResolve(name: suffix[(separator + 1)..], reading: out var reading)) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.NetPrefix}<placementId>:<reading>' naming a placement that carries a net and one of {string.Join(separator: ", ", values: WorldNetVocabulary.All)}",
                        refusal: WorldRuleRefusal.NetMalformed,
                        ruleName: ruleName
                    );
                }

                fact = new WorldNetOperand(placementId: suffix[..separator], reading: reading);
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.MachinePrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var suffix = name[WorldRuleFacts.MachinePrefix.Length..];
                var separator = suffix.IndexOf(
                    comparisonType: StringComparison.Ordinal,
                    value: ':'
                );

                if (
                    (separator < 0) ||
                    !int.TryParse(
                    s: suffix[..separator],
                    style: NumberStyles.Integer,
                    provider: CultureInfo.InvariantCulture,
                    result: out var screen
                ) ||
                    !int.TryParse(
                    s: suffix[(separator + 1)..],
                    style: NumberStyles.Integer,
                    provider: CultureInfo.InvariantCulture,
                    result: out var address
                ) ||
                    (screen < 0) ||
                    (address < 0)
                ) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.MachinePrefix}<screen>:<address>' with non-negative integers",
                        refusal: WorldRuleRefusal.MachineChannelMalformed,
                        ruleName: ruleName
                    );
                }
                if (!world.HasScreen(index: screen)) {
                    throw new RuleException(
                        detail: $"'{name}' names screen {screen}, which the document does not declare",
                        refusal: WorldRuleRefusal.ScreenUnknown,
                        ruleName: ruleName
                    );
                }

                fact = new WorldMachineMemoryOperand(
                    address: address,
                    screen: screen
                );
            } else if (
                name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.ArgMaxPrefix
            ) ||
                name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.ArgMinPrefix
            )
            ) {
                fact = ArgBody(
                    cell: cell,
                    name: name,
                    site: in site,
                    world: world
                );
            } else if (
                name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.DistancePrefix
            ) ||
                name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.LineOfSightPrefix
            )
            ) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var isDistance = name.StartsWith(
                    comparisonType: StringComparison.Ordinal,
                    value: WorldRuleFacts.DistancePrefix
                );
                var tokens = call!.Texts();
                var widthA = WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                );

                if (tokens.Length != (widthA + WorldFactsCompileContext.BodyRefTokenWidth(
                    start: widthA,
                    tokens: tokens
                ))) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{(isDistance
                        ? WorldRuleFacts.DistancePrefix
                        : WorldRuleFacts.LineOfSightPrefix)}<bodyRefA>:<bodyRefB>' (each {WorldFactsCompileContext.BodyRefVocabulary})",
                        refusal: WorldRuleRefusal.SpatialChannelMalformed,
                        ruleName: ruleName
                    );
                }

                var bodyA = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );
                var bodyB = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: widthA,
                    tokens: tokens
                );

                if (isDistance) {
                    var operand = new BodyDistanceOperand(
                        bodyA: bodyA,
                        bodyB: bodyB
                    );

                    fact = BodyFact(
                        bodyA: bodyA,
                        bodyB: bodyB,
                        cost: 1L,
                        describe: name,
                        reach: WorldDisclosureReach.Bodies,
                        read: facet => facet.Read(operand: operand),
                        rowOrdinal: -1,
                        valueKind: CellKind.Fixed,
                        world: world
                    );
                } else {
                    var operand = new LineOfSightOperand(
                        bodyA: bodyA,
                        bodyB: bodyB
                    );

                    fact = BodyFact(
                        bodyA: bodyA,
                        bodyB: bodyB,
                        cost: WorldRuleCapacity.SightTestWork,
                        describe: name,
                        reach: WorldDisclosureReach.Fields,
                        read: facet => facet.Read(operand: operand),
                        rowOrdinal: -1,
                        valueKind: CellKind.Bool,
                        world: world
                    );
                }
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.UprightPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();

                if (tokens.Length != WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                )) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.UprightPrefix}<bodyRef>' ({WorldFactsCompileContext.BodyRefVocabulary})",
                        refusal: WorldRuleRefusal.SpatialChannelMalformed,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );
                var operand = new UprightOperand(bodyA: body);

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: CellKind.Fixed,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.FactPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();
                var width = WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                );

                if (
                    (tokens.Length != (width + 1)) ||
                    !BodyFactVocabulary.TryResolve(
                    gate: out var factBit,
                    name: tokens[width]
                ) ||
                    (factBit == BodyFacts.None)
                ) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.FactPrefix}<bodyRef>:<fact>' ({WorldFactsCompileContext.BodyRefVocabulary}, then a BodyFacts name)",
                        refusal: WorldRuleRefusal.BodyFactMalformed,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );
                var operand = new BodyFactOperand(
                    body: body,
                    fact: factBit
                );

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: CellKind.Int,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.BodyPositionPrefix
            ) || name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.BodyForwardPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var axisBase = (name.StartsWith(comparisonType: StringComparison.Ordinal, value: WorldRuleFacts.BodyForwardPrefix)
                    ? BodyPositionOperand.ForwardAxis
                    : 0);
                var tokens = call!.Texts();
                var width = WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                );
                var axis = ((tokens.Length == (width + 1))
                    ? tokens[width] switch {
                        "x" => 0,
                        "y" => 1,
                        "z" => 2,
                        _ => -1,
                    }
                    : -1
                );

                if (axis < 0) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.BodyPositionPrefix}<bodyRef>:<axis>' ({WorldFactsCompileContext.BodyRefVocabulary}, then x, y or z)",
                        refusal: WorldRuleRefusal.BodyPositionMalformed,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );
                var operand = new BodyPositionOperand(
                    axis: (axisBase + axis),
                    body: body
                );

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: CellKind.Fixed,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.KinematicsPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();
                var width = WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                );

                if ((tokens.Length != (width + 1)) || !WorldKinematicsVocabulary.TryResolve(name: tokens[width], witness: out var witness)) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.KinematicsPrefix}<bodyRef>:<witness>' ({WorldFactsCompileContext.BodyRefVocabulary}, then one of {string.Join(separator: ", ", values: WorldKinematicsVocabulary.All)})",
                        refusal: WorldRuleRefusal.KinematicsMalformed,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );
                var operand = new BodyKinematicsOperand(
                    body: body,
                    witness: witness
                );

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: operand.ValueKind,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.FiredPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();
                var width = WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                );

                if ((tokens.Length != (width + 2)) || (tokens[(width + 1)] is not ("tick" or "time")) ||
                    !world.Definition.Channels.Any(predicate: declared => string.Equals(a: declared.Name, b: tokens[width], comparisonType: StringComparison.Ordinal))) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.FiredPrefix}<bodyRef>:<channel>:tick|time' ({WorldFactsCompileContext.BodyRefVocabulary}, then a channel the document declares, then tick or time)",
                        refusal: WorldRuleRefusal.FiredMalformed,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );
                var operand = new BodyFiringOperand(
                    body: body,
                    channel: tokens[width],
                    time: (tokens[(width + 1)] == "time")
                );

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: operand.ValueKind,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.EngagedPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();
                var width = WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                );

                if (
                    (tokens.Length != (width + 1)) ||
                    !int.TryParse(
                    s: tokens[width],
                    style: NumberStyles.None,
                    provider: CultureInfo.InvariantCulture,
                    result: out var screen
                ) ||
                    (WorldScreen.Find(screens: world.Definition.ScreenFrames, index: screen) is null)
                ) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.EngagedPrefix}<bodyRef>:<screen>' ({WorldFactsCompileContext.BodyRefVocabulary}, then the index of a declared screen)",
                        refusal: WorldRuleRefusal.EngagedMalformed,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );
                var operand = new EngagedOperand(
                    body: body,
                    screen: screen
                );

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: CellKind.Int,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.BodyStatePrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();
                var width = WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                );

                if (
                    (tokens.Length != (width + 1)) ||
                    !WorldBodyStateReads.TryResolveSlot(
                    definition: world.Definition,
                    kind: out var slotKind,
                    name: tokens[width],
                    slot: out var slot
                )
                ) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.BodyStatePrefix}<bodyRef>:<slot>' ({WorldFactsCompileContext.BodyRefVocabulary}, then a slot state.body or state.identity declares)",
                        refusal: WorldRuleRefusal.BodyStateMalformed,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );
                var operand = new BodyStateOperand(
                    body: body,
                    kind: slotKind,
                    slot: slot
                );

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: CellKind.Fixed,
                    world: world
                );
            } else if (IdentityRecordReadOf(name: name) is { } recordRead) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );
                fact = IdentityRecordFact(
                    name: name,
                    read: recordRead,
                    ruleName: ruleName,
                    tokens: call!.Texts(),
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.InGroupPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );
                fact = GroupMemberFact(
                    name: name,
                    ruleName: ruleName,
                    tokens: call!.Texts(),
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.BodyIndexPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();

                if (tokens.Length != WorldFactsCompileContext.BodyRefTokenWidth(start: 0, tokens: tokens)) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.BodyIndexPrefix}<bodyRef>' ({WorldFactsCompileContext.BodyRefVocabulary})",
                        refusal: WorldRuleRefusal.BodyIndexMalformed,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(channel: name, ruleName: ruleName, start: 0, tokens: tokens);
                var operand = new BodyIndexOperand(body: body);

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => Fact.Finite(kind: CellKind.Int, value: facet.ResolveBody(bodyRef: operand.Body)),
                    rowOrdinal: -1,
                    valueKind: CellKind.Int,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.IdentityPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();
                var width = WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                );

                if (
                    (tokens.Length != (width + 1)) ||
                    !CellName.TryParse(
                    candidate: tokens[width],
                    name: out _,
                    reason: out _
                )
                ) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.IdentityPrefix}<bodyRef>:<fact>' ({WorldFactsCompileContext.BodyRefVocabulary}, then a fact key)",
                        refusal: WorldRuleRefusal.IdentityFactMalformed,
                        ruleName: ruleName
                    );
                }

                fact = new WorldIdentityFactOperand(
                    body: world.ResolveBodyRef(
                        channel: name,
                        ruleName: ruleName,
                        start: 0,
                        tokens: tokens
                    ),
                    capacity: world.Definition.Population.Capacity,
                    fact: WorldFactsCompiler.QualifyIdentityFact(
                        context: world,
                        fact: tokens[width],
                        ruleName: ruleName,
                        where: $"'{name}'",
                        write: false
                    ).Value,
                    laneOrdinal: WorldFactsCompiler.ResolveIdentityLane(
                        context: world,
                        ruleName: ruleName,
                        where: $"'{name}'"
                    )
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.ParkedPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();

                if (tokens.Length != 2) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.ParkedPrefix}<bodyRef>' (a 'body:<n>' or 'argmax:<row>'/'argmin:<row>' pair)",
                        refusal: WorldRuleRefusal.ParkedChannelMalformed,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );
                var operand = new ParkedOperand(bodyA: body);

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: CellKind.Int,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.ChannelPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var seats = world.Definition.Population.LocalSeats;
                var tokens = ((call is not null)
                    ? call.Texts()
                    : name[WorldRuleFacts.ChannelPrefix.Length..].Split(separator: ':'));
                if (!world.TryResolveSeatOrBody(body: out var body, channel: name, ruleName: ruleName, start: 0, tokens: tokens, width: out var width) ||
                    (tokens.Length != (width + 1)) || string.IsNullOrEmpty(value: tokens[width])) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.ChannelPrefix}<seat>|<bodyRef>:<channelName>' with seat in 1..{seats} or {WorldFactsCompileContext.BodyRefVocabulary}",
                        refusal: WorldRuleRefusal.ChannelMalformed,
                        ruleName: ruleName
                    );
                }

                var channelName = tokens[width];

                var channelOrdinal = world.ChannelOrdinal(name: channelName);

                if (channelOrdinal < 0) {
                    throw new RuleException(
                        detail: $"'{name}' names channel '{channelName}', which the document does not declare in 'channels[]'",
                        refusal: WorldRuleRefusal.ChannelMalformed,
                        ruleName: ruleName
                    );
                }

                var operand = new ChannelOperand(
                    body: body,
                    channelOrdinal: channelOrdinal
                );

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: CellKind.Fixed,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.PointerPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );
                fact = Pointer(
                    name: name,
                    ruleName: ruleName,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.LinkPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var adjacencyName = name[WorldRuleFacts.LinkPrefix.Length..];

                if (
                    string.IsNullOrEmpty(value: adjacencyName) ||
                    adjacencyName.Contains(value: ':') ||
                    (WorldDefinitionRows.FindAdjacency(
                    adjacencies: world.Definition.Adjacencies,
                    name: adjacencyName
                ) is null)
                ) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.LinkPrefix}<adjacencyName>' naming a declared 'adjacencies' row",
                        refusal: WorldRuleRefusal.LinkChannelMalformed,
                        ruleName: ruleName
                    );
                }

                var operand = new LinkStalenessOperand(adjacencyName: adjacencyName);

                fact = BodyFact(
                    bodyA: default,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: CellKind.Int,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.NavigationPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();
                var width = WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                );

                if (
                    (tokens.Length != (width + 1)) ||
                    (tokens[width] is not ("hasPath" or "active" or "arrived" or "unreachable" or "remaining"))
                ) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.NavigationPrefix}<bodyRef>:<hasPath|active|arrived|unreachable|remaining>' ({WorldFactsCompileContext.BodyRefVocabulary})",
                        refusal: WorldRuleRefusal.SpatialChannelMalformed,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );
                var operand = new NavigationOperand(
                    bodyA: body,
                    facet: tokens[width]
                );

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Fields,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: CellKind.Int,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.ProducerPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();
                var width = WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                );
                var reasons = ((tokens.Length != (width + 1))
                    ? BodyProducerStandDown.None
                    : tokens[width] switch {
                        "held" => BodyProducerStandDown.Held,
                        "possessed" => BodyProducerStandDown.Possessed,
                        "down" => (BodyProducerStandDown.Held | BodyProducerStandDown.Possessed),
                        _ => BodyProducerStandDown.None,
                    });

                if (reasons == BodyProducerStandDown.None) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.ProducerPrefix}<bodyRef>:<held|possessed|down>' ({WorldFactsCompileContext.BodyRefVocabulary})",
                        refusal: WorldRuleRefusal.SpatialChannelMalformed,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );
                var operand = new ProducerOperand(
                    bodyA: body,
                    reasons: reasons
                );

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: CellKind.Int,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.CarryPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var tokens = call!.Texts();
                var width = WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                );
                CarryParty? party = ((tokens.Length != (width + 1))
                    ? null
                    : tokens[width] switch {
                        "carrying" => CarryParty.Carrying,
                        "carriedBy" => CarryParty.CarriedBy,
                        _ => null,
                    });

                if (party is null) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{WorldRuleFacts.CarryPrefix}<bodyRef>:<carrying|carriedBy>' ({WorldFactsCompileContext.BodyRefVocabulary})",
                        refusal: WorldRuleRefusal.SpatialChannelMalformed,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );
                var operand = new CarryOperand(
                    body: body,
                    party: party.Value
                );

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    cost: 1L,
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: -1,
                    valueKind: CellKind.Int,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.NearestPrefix
            ) || name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.TargetPrefix
            )) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );

                var targets = name.StartsWith(
                    comparisonType: StringComparison.Ordinal,
                    value: WorldRuleFacts.TargetPrefix
                );
                var tokens = call!.Texts();
                var width = WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: tokens
                );
                var currentWidth = ((targets && (tokens.Length > (width + 3)))
                    ? WorldFactsCompileContext.BodyRefTokenWidth(start: (width + 3), tokens: tokens)
                    : 0);
                var range = 0m;
                var halfAngle = 0m;

                if (targets
                    ? ((tokens.Length < (width + 3)) ||
                        (tokens.Length != (width + 3 + currentWidth)) ||
                        !decimal.TryParse(s: tokens[width + 1], style: NumberStyles.Number, provider: CultureInfo.InvariantCulture, result: out range) ||
                        !decimal.TryParse(s: tokens[width + 2], style: NumberStyles.Number, provider: CultureInfo.InvariantCulture, result: out halfAngle) ||
                        (range <= 0m) ||
                        (halfAngle <= 0m) ||
                        (halfAngle > 180m))
                    : (tokens.Length != (width + 1))) {
                    throw new RuleException(
                        detail: (targets
                            ? $"'{name}' does not spell '{WorldRuleFacts.TargetPrefix}<bodyRef>:<row>:<range>:<halfAngleDegrees>[:<currentBodyRef>]' ({WorldFactsCompileContext.BodyRefVocabulary}, then the keyed tag row, a positive range in metres, a half-angle in (0, 180] degrees and an optional body to cycle from)"
                            : $"'{name}' does not spell '{WorldRuleFacts.NearestPrefix}<bodyRef>:<row>' ({WorldFactsCompileContext.BodyRefVocabulary}, then the keyed tag row)"),
                        refusal: WorldRuleRefusal.SpatialChannelMalformed,
                        ruleName: ruleName
                    );
                }

                var from = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: tokens
                );

                _ = RuleCompiler.ResolveNumericRow(
                    channel: name,
                    context: world,
                    malformed: WorldRuleRefusal.SpatialChannelMalformed,
                    name: tokens[width],
                    requireKeyed: true,
                    ruleName: ruleName
                );

                var rowOrdinal = RuleCompiler.ResolveRowOrdinal(
                    context: world,
                    name: tokens[width]
                );
                var current = ((currentWidth > 0)
                    ? world.ResolveBodyRef(
                        channel: name,
                        ruleName: ruleName,
                        start: (width + 3),
                        tokens: tokens
                    )
                    : (CompiledBodyRef?)null);
                var operand = new NearestOperand(
                    bodyA: from,
                    envelope: (targets
                        ? new WorldTargetEnvelope(
                            Current: current,
                            HalfAngle: FixedQ4816.FromDegrees(degrees: (double)halfAngle),
                            Range: FixedQ4816.FromDouble(value: (double)range)
                        )
                        : null),
                    row: tokens[width],
                    stateHandle: world.Catalog.Descriptors[rowOrdinal].Handle
                );

                // The walk visits the tag row's held cells, so it is priced at the most the row can hold, never the
                // population's capacity.
                fact = BodyFact(
                    bodyA: from,
                    bodyB: (current ?? default),
                    cost: Math.Min(world.RowCapacity(rowOrdinal: rowOrdinal), world.Definition.Population.Capacity),
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: rowOrdinal,
                    valueKind: CellKind.Int,
                    world: world
                );
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldRuleFacts.ClockPrefix
            )) {
                var tokens = call!.Tokens();

                // The facet word names the value; an "At" suffix reads it at an input event's captured time, which
                // takes the same owner, channel, kind and occurrence arguments as an inputTime read.
                var facetWord = ((tokens.Length >= 3) ? tokens[2] : "");
                var atInput = facetWord.EndsWith(
                    comparisonType: StringComparison.Ordinal,
                    value: "At"
                );
                var clockFacet = (atInput ? facetWord[..^2] : facetWord) switch {
                    "phaseError" => ClockFacet.PhaseError,
                    "beat" => ClockFacet.Beat,
                    "bar" => ClockFacet.Bar,
                    "beatInBar" => ClockFacet.BeatInBar,
                    _ => ((ClockFacet?)null),
                };

                if (
                    (clockFacet is null) ||
                    (atInput ? (tokens.Length < 7) : (tokens.Length != 3))
                ) {
                    throw new RuleException(
                        detail: "clock read requires $clock:<music>:phaseError|beat|bar|beatInBar, or the same name with At and an input owner, channel, kind and occurrence",
                        refusal: RuleRefusal.StateCellUnaddressable,
                        ruleName: ruleName
                    );
                }
                if (key is not null) {
                    throw new RuleException(
                        detail: $"{facetWord} does not accept key",
                        refusal: RuleRefusal.StateCellUnaddressable,
                        ruleName: ruleName
                    );
                }
                if (
                    (world.Definition.Music is not { Count: > 0 } music) ||
                    (music[0]?.Name != tokens[1])
                ) {
                    throw new RuleException(
                        detail: $"'{tokens[1]}' does not name the document's declared music row",
                        refusal: RuleRefusal.StateCellUnaddressable,
                        ruleName: ruleName
                    );
                }

                if (atInput) {
                    var input = CompileInput(new ChannelCall("inputTime", call.Arguments.Skip(count: 2).ToArray()), world, ruleName);
                    var clock = new ClockOperand(facet: clockFacet!.Value, input: input);

                    fact = BodyFact(clock.ValueKind, world, (input.Owner.Body ?? default), default, -1, InputReadWork(definition: world.Definition, input: input),
                        facet => facet.Read(operand: clock), name, WorldDisclosureReach.Bodies, payload: clock);
                } else { fact = new WorldClockOperand(facet: clockFacet!.Value); }
            } else if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: BoardCellOfPrefix
            )) {
                if (key is not null) {
                    throw new RuleException(
                        detail: "cellOf does not accept key",
                        refusal: RuleRefusal.StateCellUnaddressable,
                        ruleName: ruleName
                    );
                }

                var tokens = call!.Texts(start: 1);
                var row = world.FindRow(name: tokens[0]);

                if (
                    (row?.EffectiveDomain is not StateDomain.CellsOf board) ||
                    (world.FindTopology(name: board.Topology) is not { } topology)
                ) {
                    throw new RuleException(
                        detail: $"'{tokens[0]}' names no discrete board row",
                        refusal: RuleRefusal.StateCellUnaddressable,
                        ruleName: ruleName
                    );
                }

                var bodyTokens = tokens[1..];

                if (bodyTokens.Length != WorldFactsCompileContext.BodyRefTokenWidth(
                    start: 0,
                    tokens: bodyTokens
                )) {
                    throw new RuleException(
                        detail: $"'{name}' does not spell '{BoardCellOfPrefix}<row>:<bodyRef>' ({WorldFactsCompileContext.BodyRefVocabulary})",
                        refusal: RuleRefusal.StateCellUnaddressable,
                        ruleName: ruleName
                    );
                }

                var body = world.ResolveBodyRef(
                    channel: name,
                    ruleName: ruleName,
                    start: 0,
                    tokens: bodyTokens
                );
                var operand = new BoardCellOfOperand(
                    bodyA: body,
                    row: row.Name.Value,
                    topology: board.Topology
                );

                fact = BodyFact(
                    bodyA: body,
                    bodyB: default,
                    // Grid, box and hex resolve directly; only authored/generated graph centres are scanned.
                    cost: ((topology.Kind is TopologyKind.Graph or TopologyKind.Tiling) ? topology.CellCount : 1L),
                    describe: name,
                    reach: WorldDisclosureReach.Bodies,
                    payload: operand,
                    read: facet => facet.Read(operand: operand),
                    rowOrdinal: RuleCompiler.ResolveRowOrdinal(
                        context: world,
                        name: row.Name.Value
                    ),
                    valueKind: CellKind.Int,
                    world: world
                );
            } else if (WorldCurveOperand.ReadingOf(channel: call?.Channel) is { } curveReading) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );
                fact = WorldCurveOperand.Compile(
                    call: call!,
                    name: name,
                    reading: curveReading,
                    ruleName: ruleName,
                    world: world
                );
            } else if (BoardSeatFacetOf(name: name) is { } seatFacet) {
                RuleCompiler.RefuseKeyOnReservedChannel(
                    key: cell,
                    keyFieldLabel: site.KeyFieldLabel,
                    name: name,
                    ruleName: ruleName
                );
                fact = BoardSeat(
                    facet: seatFacet,
                    name: name,
                    ruleName: ruleName,
                    tokens: call!.Texts(start: 1),
                    world: world
                );
            }

            return (fact is not null);
        }

        private static BoardSeatFacet? BoardSeatFacetOf(string name) {
            if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: BoardEngagedPrefix
            )) {
                return BoardSeatFacet.Engaged;
            }

            if (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: BoardPointerPrefix
            )) {
                return BoardSeatFacet.Pointer;
            }

            return (name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: BoardSidePrefix
            )
                ? BoardSeatFacet.Side
                : null);
        }
        // $board:engaged|pointer|side:<row>:<seat>|<bodyRef> — a board row whose topology a placement's board facet
        // anchors with an engagement, and the body that plays: a 1-based local seat or any body reference, a chair's
        // holder ('chair:<row>:<side>') among them.
        private static WorldBodyFactOperand BoardSeat(BoardSeatFacet facet, string name, string ruleName, string[] tokens, WorldFactsCompileContext world) {
            var seats = world.Definition.Population.LocalSeats;

            if ((tokens.Length < 2) ||
                !world.TryResolveSeatOrBody(body: out var body, channel: name, ruleName: ruleName, start: 1, tokens: tokens, width: out var width) ||
                (tokens.Length != (width + 1))) {
                throw new RuleException(
                    detail: $"'{name}' does not spell '$board:engaged|pointer|side:<row>:<seat>|<bodyRef>' with seat in 1..{seats} or {WorldFactsCompileContext.BodyRefVocabulary}",
                    refusal: RuleRefusal.StateCellUnaddressable,
                    ruleName: ruleName
                );
            }

            var operand = new BoardSeatOperand(
                body: body,
                facet: facet,
                placementId: world.Definition.Placements[world.TabletopOrdinal(channel: name, engageable: (facet != BoardSeatFacet.Pointer), rowName: tokens[0], ruleName: ruleName)].Id,
                row: tokens[0]
            );

            return BodyFact(
                bodyA: body,
                bodyB: default,
                cost: 1L,
                describe: name,
                payload: operand,
                reach: WorldDisclosureReach.Bodies,
                read: reader => reader.Read(operand: operand),
                rowOrdinal: -1,
                valueKind: CellKind.Int,
                world: world
            );
        }
    }
}
