using System.CommandLine;

using Puck.Transpiler.Diagnostics;
using Puck.World;
using Puck.World.Authoring;
using Puck.World.Server;

namespace Puck.Cli.Creation;

/// <summary>
/// <c>puck creation</c> — the offline reads of a creation: <c>stats --world &lt;path&gt; [--prototype &lt;id&gt;
/// [--choose &lt;register&gt;=&lt;value&gt;...]]</c> reports a creation's shape budget and feature
/// usage, a PUCK122 warning line for each blend joining shapes that move independently
/// (<see cref="CreationMotion.MovingBlends"/>), field-scope clamps and segments, then constructs the world's deterministic contact field, and <c>shape --world
/// &lt;path&gt; --prototype &lt;id&gt; [--shape &lt;name&gt;...]</c> reads each shape's law (<see cref="CreationShapeLaws"/>),
/// the twin of the in-engine <c>creation.shape</c>, and <c>preview</c> draws a prototype's CPU-baked rest mesh
/// (<see cref="CreationPreviewCommand"/>). Exit codes: 0 succeeded; 1 the creation's geometry or the world's contact
/// field failed its inspection (stats); 2 a usage error, a document that does not load, or an unknown prototype or shape
/// name.
/// </summary>
public static partial class CreationCommand {
    public static Command Create() => new(
        description: "Inspect a prototype's creation offline: its field budget, each shape's law, and a CPU-baked preview.",
        name: "creation"
    ) {
        CreationPreviewCommand.Create(),
        ShapeCommand(),
        StatsCommand(),
    };

    private static Command StatsCommand() {
        var worldArgument = new Argument<string?>(name: "world") { Arity = ArgumentArity.ZeroOrOne, Description = "The world document to inspect (or pass --world)." };
        var worldOption = new Option<string?>(name: "--world") { Description = "The world document to inspect." };
        var prototypeOption = new Option<string?>(name: "--prototype") { Description = "Limit to one prototype id (default: every prototype carrying a creation document)." };
        var chooseOption = CliAttachmentChoices.Option();
        var command = new Command(
            description: "Reports a creation's expanded field work and encoded bytes, counts by primitive/blend, which shapes use domain/onion/twist/bend/rounding, palette slot usage, and global/shared field clamps and segments for static and pooled rest geometry. Constructs the whole world's deterministic contact field, including solid placements, even when a prototype filter is supplied. With --choose and --prototype, reports the creation composed with the attachments its look's choices pick.",
            name: "stats"
        ) { worldArgument, worldOption, prototypeOption, chooseOption };

        _ = command.Examples(
            "puck creation stats worlds/debug/labs/attachments.puck",
            "puck creation stats worlds/debug/labs/attachments.puck --prototype attach-figure"
        );
        command.Validators.Add(item: result => {
            var hasArg = !string.IsNullOrWhiteSpace(value: result.GetValue(argument: worldArgument));
            var hasOpt = !string.IsNullOrWhiteSpace(value: result.GetValue(option: worldOption));

            if (!hasArg && !hasOpt) {
                result.AddError(errorMessage: "A world document is required: pass it positionally or with '--world <path>'.");
            } else if (hasArg && hasOpt) {
                result.AddError(errorMessage: "Pass the world document either positionally or with '--world', not both.");
            }
        });
        command.SetAction(action: parseResult => RunStats(
            choose: (parseResult.GetValue(option: chooseOption) ?? []),
            prototypeId: parseResult.GetValue(option: prototypeOption),
            worldPath: (parseResult.GetValue(option: worldOption) ?? parseResult.GetValue(argument: worldArgument)!)
        ));

        return command;
    }
    private static Command ShapeCommand() {
        var worldArgument = new Argument<string?>(name: "world") { Arity = ArgumentArity.ZeroOrOne, Description = "The world document to inspect (or pass --world)." };
        var worldOption = new Option<string?>(name: "--world") { Description = "The world document to inspect." };
        var prototypeOption = new Option<string>(name: "--prototype") { Description = "The prototype id whose creation to read.", Required = true };
        var shapeOption = new Option<string[]>(name: "--shape") { AllowMultipleArgumentsPerToken = true, Description = "Limit to the named shapes (default: every shape)." };
        var command = new Command(
            description: "Reads back each shape's law, as the in-engine creation.shape does: what the renderer lowers it to, whether that field is exact, a bound (its gain and step scale) or uncertified, whether the fixed-point evaluator interprets it, and what deterministic contact makes of it on a solid placement.",
            name: "shape"
        ) { worldArgument, worldOption, prototypeOption, shapeOption };

        command.Validators.Add(item: result => {
            var hasArg = !string.IsNullOrWhiteSpace(value: result.GetValue(argument: worldArgument));
            var hasOpt = !string.IsNullOrWhiteSpace(value: result.GetValue(option: worldOption));

            if (!hasArg && !hasOpt) {
                result.AddError(errorMessage: "A world document is required: pass it positionally or with '--world <path>'.");
            } else if (hasArg && hasOpt) {
                result.AddError(errorMessage: "Pass the world document either positionally or with '--world', not both.");
            }
        });
        command.SetAction(action: parseResult => RunShape(
            prototypeId: parseResult.GetValue(option: prototypeOption)!,
            shapeNames: (parseResult.GetValue(option: shapeOption) ?? []),
            worldPath: (parseResult.GetValue(option: worldOption) ?? parseResult.GetValue(argument: worldArgument)!)
        ));

        return command;
    }
    private static int RunShape(string worldPath, string prototypeId, string[] shapeNames) {
        if (!CliWorldDocuments.TryLoad(definition: out var definition, fullPath: out var fullPath, path: worldPath, verb: "creation shape")) {
            return CliExit.Refused;
        }

        var creations = definition.Creations;

        if (WorldDefinitionRows.FindCreation(creations: creations, id: prototypeId) is not { } creation) {
            return CliExit.Refuse(verb: "creation shape", what: $"'{fullPath}'", why: $"names no prototype '{prototypeId}'; prototypes: {string.Join(separator: ", ", values: creations.Select(selector: static candidate => candidate.Id.Value))}");
        }

        // Normalized and in the engine frame, as the World's creation.shape reads it.
        var document = creation.EngineDocument;
        var shapes = (document.Shapes ?? []);
        var selected = new List<int>();

        foreach (var name in shapeNames) {
            var found = shapes.ToList().FindIndex(match: shape => string.Equals(a: shape.Name?.Value, b: name, comparisonType: StringComparison.Ordinal));

            if (found < 0) {
                return CliExit.Refuse(verb: "creation shape", what: $"'{prototypeId}'", why: $"has no shape named '{name}'; shapes: {string.Join(separator: ", ", values: shapes.Select(selector: static (shape, at) => (shape.Name?.Value ?? $"#{at}")))}");
            }
            selected.Add(item: found);
        }

        var laws = ((selected.Count == 0)
            ? CreationShapeLaws.Of(document: document)
            : [.. selected.Select(selector: index => CreationShapeLaws.Of(document: document, index: index))]);

        Console.Out.WriteLine(value: CreationShapeLaws.Describe(laws: laws, prototype: prototypeId, shapeCount: shapes.Count, verb: "creation shape"));

        return CliExit.Success;
    }
    private static int RunStats(string worldPath, string? prototypeId, string[] choose) {
        if (!CliAttachmentChoices.TryRead(choose: out var held, error: out var chooseError, values: choose)) {
            return CliExit.Refuse(verb: "creation stats", what: "--choose", why: $"{chooseError}.");
        }
        if ((held.Count > 0) && (prototypeId is null)) {
            return CliExit.Refuse(verb: "creation stats", what: "--choose", why: "composes one prototype; name it with --prototype.");
        }
        if (!CliWorldDocuments.TryLoad(definition: out var loaded, fullPath: out var fullPath, path: worldPath, verb: "creation stats")) {
            return CliExit.Refused;
        }

        var definition = loaded;

        var prototypes = definition.Creations
            .Where(predicate: p => (p.Document is not null))
            .Where(predicate: p => ((prototypeId is null) || string.Equals(
            a: p.Id,
            b: prototypeId,
            comparisonType: StringComparison.Ordinal
        )))
            .ToList();

        if (prototypes.Count == 0) {
            return CliExit.Refuse(verb: "creation stats", what: $"'{fullPath}'", why: ((prototypeId is null)
                ? "declares no prototype carrying a creation document."
                : $"names no prototype '{prototypeId}' with a creation document."));
        }
        if (held.Count > 0) {
            if (CliAttachmentChoices.Compose(choose: held, definition: definition, error: out var composeError, prototype: prototypes[0]) is not { } composed) {
                return CliExit.Refuse(verb: "creation stats", what: $"'{prototypes[0].Id}'", why: $"{composeError}.");
            }

            Console.Out.WriteLine(value: $"[{prototypes[0].Id}] composed as {composed.Hash} from {string.Join(separator: " + ", values: (composed.ComposedFrom ?? [composed]).Select(selector: static row => row.Id.Value))}");
            prototypes = [composed];
        }

        foreach (var prototype in prototypes) {
            ReportPrototype(
                document: prototype.Document!,
                id: prototype.Id
            );
            try {
                ReportStepClamps(
                    definition: definition,
                    prototype: prototype
                );
            } catch (Exception exception) when ((exception is InvalidOperationException or ArgumentException)) {
                return Found(what: $"'{prototype.Id}'", why: $"step-clamp inspection failed: {exception.Message.ReplaceLineEndings(replacementText: " ")}");
            }
        }

        try {
            if (!WorldSolidField.TryBuild(
                definition,
                out _,
                out var contactReason
            )) {
                return Found(what: "the world", why: $"contact inspection failed: {contactReason}");
            }
        } catch (Exception exception) when ((exception is InvalidOperationException or ArgumentException)) {
            return Found(what: "the world", why: $"contact inspection failed: {exception.Message.ReplaceLineEndings(replacementText: " ")}");
        }

        Console.Out.WriteLine(value: "  contact: accepted — the world's deterministic field compiled, including solid placements and screens; render-only facets remain omitted.");
        return CliExit.Success;
    }
    // A finding the inspection made about the document (a geometry it cannot stamp, a contact field that does not
    // compile): the check ran and found a problem, named on standard error.
    private static int Found(string what, string why) {
        Console.Error.WriteLine(value: $"puck creation stats: {what}: {why}");

        return CliExit.Failed;
    }
    private static void ReportPrototype(string id, CreationDocument document) {
        var shapes = (document.Shapes ?? []);
        var stampShapes = document.StampShapeCount();

        Console.Out.WriteLine(value: $"[{id}] shapes: {shapes.Count}, expanded field shapes: {stampShapes}; bake work and encoded bytes are reported below, with no shape-count ceiling.");

        WriteHistogram(
            label: "primitive",
            values: shapes.Select(selector: static s => s.Type.ToString())
        );
        WriteHistogram(
            label: "blend",
            values: shapes.Select(selector: static s => (s.Blend?.ToString() ?? "Union"))
        );
        Console.Out.WriteLine(value: $"  domain: {shapes.Count(predicate: static s => (s.Domain is { Count: > 0 }))}, onion: {shapes.Count(predicate: static s => (s.Onion is > 0))}, twist: {shapes.Count(predicate: static s => (s.Twist is not (null or 0f)))}, bend: {shapes.Count(predicate: static s => (s.Bend is not (null or 0f)))}, rounding: {shapes.Count(predicate: static s => (s.Rounding is > 0))}, dilate: {shapes.Count(predicate: static s => (s.Dilate is > 0))}, lift: {shapes.Count(predicate: static s => (s.Lift is not null))}, chamfer: {shapes.Count(predicate: static s => (s.Chamfer is > 0))}, panel: {shapes.Count(predicate: static s => (s.Panel is not null))}");

        foreach (var shape in shapes) {
            List<string> facets = [];

            if (shape.Flare is not null) { facets.Add(item: "flare"); }
            if (shape.Shear is not null) { facets.Add(item: "shear"); }
            if (shape.Bumps is { Count: > 0 }) { facets.Add(item: "bumps"); }
            if (shape.Warp is not null) { facets.Add(item: "warp"); }
            if (shape.Displace is not null) { facets.Add(item: "displace"); }
            if (shape.Elongate is not null) { facets.Add(item: "elongate"); }
            if (shape.Erode is not null) { facets.Add(item: "erode"); }
            if (shape.Cells is not null) { facets.Add(item: "cells"); }
            if (facets.Count > 0) {
                Console.Out.WriteLine(value: $"  shape {shape.Id} ({(shape.Name?.Value ?? shape.Type.ToString())}): {string.Join(
                    separator: ", ",
                    values: facets
                )}");
            }
        }

        foreach (var part in CreationPartCompiler.Compile(document: document).Slots) {
            Console.Out.WriteLine(value: $"  part: {part.PartId} anchor {CreationMotion.NameOf(document: document, index: part.TransformSlot)}, shapes {string.Join(separator: ", ", values: (part.Shapes ?? [part.TransformSlot]).Select(selector: shape => CreationMotion.NameOf(document: document, index: shape)))}");
        }

        var rig = CreationRig.Of(document: document);

        if (rig.Animates) {
            var owners = Enumerable.Range(start: 0, count: shapes.Count).Where(predicate: index => (rig.Owner(shape: index) == index)).ToArray();

            Console.Out.WriteLine(value: $"  rig: drivers {rig.Drivers.Count}, clips {rig.Clips.Count}, effectors {rig.Effectors.Count}, terms {rig.AllTerms.Length} (most on one shape {rig.MostTerms}), moving slots {owners.Length}, reach {(float.IsFinite(f: rig.Reach) ? rig.Reach.ToString(format: "G6", provider: System.Globalization.CultureInfo.InvariantCulture) : $"unbounded: {rig.ReachRefusal}")}, reads {string.Join(separator: ", ", values: rig.Reads.Select(selector: static read => read.ToString()))}");
            foreach (var owner in owners) {
                Console.Out.WriteLine(value: $"    slot: {CreationMotion.NameOf(document: document, index: owner)} ({rig.Writers(shape: owner).ToString().ToLowerInvariant()})");
            }
        }
        foreach (var blend in CreationMotion.MovingBlends(rig: rig)) {
            var label = (CreationMotion.Creases(blend: blend, rig: rig) ? $"warning {PuckDiagnosticCodes.MovingBlend}" : "skin");

            Console.Out.WriteLine(value: $"  {label}: '{id}' {CreationMotion.Describe(blend: blend, rig: rig)}");
        }
        foreach (var unplayed in rig.Unplayed) {
            Console.Out.WriteLine(value: $"  warning {PuckDiagnosticCodes.UnplayedMotion}: '{id}' {CreationMotion.DescribeUnplayed(rig: rig, unplayed: unplayed)}");
        }
        foreach (var contest in rig.Contests) {
            Console.Out.WriteLine(value: $"  warning {PuckDiagnosticCodes.EffectorContest}: '{id}' {CreationMotion.DescribeContest(contest: contest, rig: rig)}");
        }
        foreach (var shape in CreationMotion.UngroupedBlends(rig: rig)) {
            Console.Out.WriteLine(value: $"  warning {PuckDiagnosticCodes.UngroupedBlend}: '{id}' {CreationMotion.DescribeUngrouped(document: document, shape: shape)}");
        }

        if (document.Palette is { Count: > 0 } palette) {
            var usage = new int[palette.Count];

            foreach (var shape in shapes) {
                if (
                    (shape.Material is { } slot) &&
                    (slot >= 0) &&
                    (slot < usage.Length)
                ) {
                    usage[slot]++;
                }
            }

            Console.Out.WriteLine(value: $"  palette: {string.Join(
                separator: ", ",
                values: usage.Select(selector: (count, index) => $"{index}={count}")
            )}");
        }
    }
    private static void WriteHistogram(string label, IEnumerable<string> values) {
        var counts = values
            .GroupBy(keySelector: static v => v)
            .OrderByDescending(keySelector: static g => g.Count())
            .Select(selector: g => $"{g.Key}={g.Count()}");

        Console.Out.WriteLine(value: $"  {label}: {string.Join(
            separator: ", ",
            values: counts
        )}");
    }
}
