using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Puck.SignedDistance;

namespace Puck.Analyzers;

[Generator(LanguageNames.CSharp)]
public sealed class SdfFieldCatalogueGenerator : IIncrementalGenerator {
    private const string FieldNamespace = "Puck.SignedDistance";

    public void Initialize(IncrementalGeneratorInitializationContext context) {
        var entries = context.SyntaxProvider.ForAttributeWithMetadataName(
            fullyQualifiedMetadataName: FieldNamespace + ".SdfFieldEntryAttribute",
            predicate: static (node, _) => node is ClassDeclarationSyntax,
            transform: static (entry, cancellationToken) => Read(entry, cancellationToken)
        );
        context.RegisterSourceOutput(entries.Collect(), static (output, entries) => Emit(output, entries));

        // The blend catalogue is the product of its seam profiles and roles (SdfFieldFormulas.BlendCells), read from this
        // generator's compiled copy of the formulas: the enum and the readers' dispatch come from the cells, never from a
        // hand-written entry per value.
        var blends = context.SyntaxProvider.ForAttributeWithMetadataName(
            fullyQualifiedMetadataName: FieldNamespace + ".SdfBlendCatalogueAttribute",
            predicate: static (node, _) => node is ClassDeclarationSyntax,
            transform: static (catalogue, _) => catalogue.TargetSymbol.Name
        );
        context.RegisterSourceOutput(blends, static (output, catalogue) => EmitBlends(output, catalogue));

        // A formula machine's host reader completes the struct that names its definition (SdfFormulaMachine).
        var machines = context.SyntaxProvider.ForAttributeWithMetadataName(
            fullyQualifiedMetadataName: FieldNamespace + ".SdfFormulaMachineAttribute",
            predicate: static (node, _) => node is StructDeclarationSyntax,
            transform: static (machine, _) => new Machine(
                machine.TargetSymbol.ContainingNamespace.ToDisplayString(),
                machine.TargetSymbol.Name,
                (string)machine.Attributes[0].ConstructorArguments[0].Value!,
                machine.TargetNode.GetLocation()
            )
        );
        context.RegisterSourceOutput(machines, static (output, machine) => EmitMachine(output, machine));
    }

    private static void EmitMachine(SourceProductionContext context, Machine machine) {
        var definition = typeof(SdfFieldFormulas).GetField(machine.Definition, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)?.GetValue(null) as SdfFormulaMachine;

        if (definition is null || definition.Name != machine.Struct) {
            context.ReportDiagnostic(Diagnostic.Create(InvalidMachine, machine.Location, machine.Definition, machine.Struct));
            return;
        }
        context.AddSource(machine.Struct + ".Machine.g.cs", definition.EmitCSharp(machine.Namespace, machine.Definition));
    }

    private static Entry Read(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken) {
        var type = (INamedTypeSymbol)context.TargetSymbol;
        var catalogue = type.ContainingType;
        var entryContract = type.BaseType!;
        var facets = ImmutableArray.CreateBuilder<Facet>();
        var shaders = ImmutableArray.CreateBuilder<string>();
        var formulas = ImmutableArray.CreateBuilder<FormulaUse>();
        Location? invalidFormula = null;
        // A facet whose action enum carries a Formula member (the C# point reader) says whether the generated formula
        // or a hand-written escape answers; it must agree with the entry's Formula.
        (bool Formula, Location Location)? reader = null;
        // A facet whose action enum carries a Lowered member (a box rule) says the formula's interval lowering answers,
        // which the formula must then have (UnloweredRule).
        Location? lowered = null;

        foreach (var member in entryContract.GetMembers()) {
            if (member is not IPropertySymbol property) { continue; }
            // A formula an entry may leave out is virtual and null on the contract; every other facet is abstract.
            if (!property.IsAbstract && !(property.IsVirtual && property.Type.Name == nameof(SdfFormula))) { continue; }
            if (property.Type.Name == "SdfShaderAction") {
                shaders.Add(property.Name);
                continue;
            }
            var implementation = type.GetMembers(property.Name).OfType<IPropertySymbol>().SingleOrDefault();
            if (implementation is null) { continue; } // The C# compiler reports the missing abstract override.

            var syntax = (PropertyDeclarationSyntax)implementation.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken);
            if (property.Type.Name == nameof(SdfFormula)) {
                var formulaExpression = syntax.ExpressionBody?.Expression;
                var symbol = formulaExpression is null ? null : context.SemanticModel.GetSymbolInfo(formulaExpression, cancellationToken).Symbol;
                if (symbol is IFieldSymbol { IsStatic: true } field && field.ContainingType.Name == nameof(SdfFieldFormulas)) {
                    formulas.Add(new FormulaUse(property.Name, field.Name));
                } else if (formulaExpression?.IsKind(SyntaxKind.NullLiteralExpression) != true) {
                    invalidFormula = syntax.Identifier.GetLocation();
                }
                continue;
            }
            var value = syntax.ExpressionBody is { Expression: { } expression }
                ? context.SemanticModel.Compilation.GetSemanticModel(expression.SyntaxTree).GetConstantValue(expression, cancellationToken)
                : default;
            var facetType = property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var constant = value.HasValue ? FormatConstant(value.Value, facetType) : null;
            facets.Add(new Facet(property.Name, facetType, constant, syntax.Identifier.GetLocation()));
            if (property.Type.TypeKind == TypeKind.Enum && property.Type.GetMembers("Formula").OfType<IFieldSymbol>().FirstOrDefault() is { HasConstantValue: true } formulaMember) {
                reader = (value.HasValue && Equals(value.Value, formulaMember.ConstantValue), syntax.Identifier.GetLocation());
            }
            if (value.HasValue && property.Type.TypeKind == TypeKind.Enum && property.Type.GetMembers("Lowered").OfType<IFieldSymbol>().FirstOrDefault() is { HasConstantValue: true } loweredMember &&
                Equals(value.Value, loweredMember.ConstantValue)) {
                lowered = syntax.Identifier.GetLocation();
            }
        }
        var readerMismatch = reader is { } declared && declared.Formula != formulas.Any(static use => use.Property == "Formula") ? declared.Location : null;

        var arguments = catalogue.GetAttributes().Single(static attribute => attribute.AttributeClass?.Name == "SdfFieldCatalogueAttribute").ConstructorArguments;
        return new Entry(
            catalogue.Name,
            type.Name,
            (int)context.Attributes[0].ConstructorArguments[0].Value!,
            (string)arguments[0].Value!,
            (bool)arguments[1].Value!,
            Documentation(catalogue, cancellationToken),
            Documentation(type, cancellationToken),
            facets.ToImmutable(),
            shaders.ToImmutable(),
            formulas.ToImmutable(),
            invalidFormula,
            readerMismatch,
            lowered
        );
    }

    private static string? FormatConstant(object? value, string type) => value switch {
        bool flag => flag ? "true" : "false",
        int or uint or byte or ushort => "(" + type + ")" + Convert.ToString(value, CultureInfo.InvariantCulture),
        _ => null,
    };

    private static string Documentation(INamedTypeSymbol type, CancellationToken cancellationToken) => string.Concat(
        type.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken).GetLeadingTrivia()
            .Where(static trivia => trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia))
            .Select(static trivia => trivia.ToFullString())
    );

    private static readonly DiagnosticDescriptor NonconstantFacet = new(
        id: "PUCKFIELD001",
        title: "Field facets must be constants",
        messageFormat: "Field facet '{0}' must be a constant expression",
        category: "Puck.Field",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor InvalidFormula = new(
        id: "PUCKFIELD002",
        title: "Field formula must name a shared definition",
        messageFormat: "Use a field from SdfFieldFormulas, or null for an entry whose readers are hand-written target escapes",
        category: "Puck.Field",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor ReaderMismatch = new(
        id: "PUCKFIELD003",
        title: "Field reader must match the formula",
        messageFormat: "Declare the Formula reader exactly when the entry names a shared formula",
        category: "Puck.Field",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor InvalidMachine = new(
        id: "PUCKFIELD004",
        title: "Formula machine must name a shared definition",
        messageFormat: "'{0}' must name a static SdfFormulaMachine field of SdfFieldFormulas whose name is '{1}'",
        category: "Puck.Field",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor UnboundedBlend = new(
        id: "PUCKFIELD005",
        title: "Blend cell must lower to intervals",
        messageFormat: "Blend cell '{0}' reads a formula node the interval reader does not lower, so its box bounds would be unbounded",
        category: "Puck.Field",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor UnloweredRule = new(
        id: "PUCKFIELD006",
        title: "A lowered interval rule must lower to intervals",
        messageFormat: "Entry '{0}' declares its box rule Lowered, but it names no formula the interval reader lowers, so its box bounds would be unbounded; keep a hand-written rule",
        category: "Puck.Field",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static void Emit(SourceProductionContext context, ImmutableArray<Entry> entries) {
        foreach (var group in entries.GroupBy(static entry => entry.Catalogue)) {
            var ordered = group.OrderBy(static entry => entry.Id).ToArray();
            var catalogue = group.Key;
            var discriminator = ordered[0].Discriminator;
            var source = new StringBuilder("// <auto-generated/>\nnamespace Puck.SignedDistance;\n\n");
            foreach (var entry in ordered) {
                if (entry.InvalidFormula is { } location) {
                    context.ReportDiagnostic(Diagnostic.Create(InvalidFormula, location));
                }
                if (entry.ReaderMismatch is { } reader) {
                    context.ReportDiagnostic(Diagnostic.Create(ReaderMismatch, reader));
                }
                // A lowered box rule with no formula at all; one whose formula does not lower is refused with the
                // formulas' interval overloads (EmitFormulaEvaluator).
                if ((entry.Lowered is { } lowered) && !entry.Formulas.Any(static use => use.Property == "Formula")) {
                    context.ReportDiagnostic(Diagnostic.Create(UnloweredRule, lowered, entry.Name));
                }
            }

            source.AppendLine("#pragma warning disable CS1591 // Preserve the catalogue's documented enum members.");
            source.Append(ordered[0].CatalogueDocumentation).AppendLine($"public enum {discriminator}{(ordered[0].Unsigned ? " : uint" : "")} {{");
            foreach (var entry in ordered) {
                source.Append(entry.Documentation);
                source.AppendLine($"    {entry.Name} = {entry.Id.ToString(CultureInfo.InvariantCulture)},");
            }
            source.AppendLine("}");
            source.AppendLine("#pragma warning restore CS1591");
            source.AppendLine();
            source.AppendLine($"public static partial class {catalogue} {{");
            source.AppendLine($"    internal static bool Contains({discriminator} value) => value is {string.Join(" or ", ordered.Select(entry => discriminator + "." + entry.Name))};");
            foreach (var facet in ordered.SelectMany(static entry => entry.Facets).GroupBy(static facet => (facet.Name, facet.Type))) {
                var name = facet.Key.Name == "Resources" ? "GetResources" : facet.Key.Name;
                source.AppendLine($"    internal static {facet.Key.Type} {name}Of({discriminator} value) => value switch {{");
                foreach (var entry in ordered) {
                    foreach (var arm in entry.Facets.Where(arm => arm.Name == facet.Key.Name)) {
                        if (arm.Constant is { } constant) {
                            source.AppendLine($"        {discriminator}.{entry.Name} => {constant},");
                        } else {
                            context.ReportDiagnostic(Diagnostic.Create(NonconstantFacet, arm.Location, arm.Name));
                        }
                    }
                }
                source.AppendLine($"        _ => throw new global::System.ArgumentOutOfRangeException(nameof(value), value, \"No {facet.Key.Name} facet for this field entry.\"),");
                source.AppendLine("    };");
            }
            foreach (var shader in ordered[0].Shaders) {
                source.AppendLine("    /// <summary>Enumerates the shader actions for this reader in encoding order.</summary>");
                source.AppendLine($"    public static global::System.Collections.Generic.IEnumerable<({discriminator} Value, SdfShaderAction Action)> {shader}Actions() {{");
                foreach (var entry in ordered) {
                    source.AppendLine($"        yield return ({discriminator}.{entry.Name}, new {entry.Name}().{shader});");
                }
                source.AppendLine("    }");
            }
            var formulas = ordered.SelectMany(static entry => entry.Formulas.Select(use => (Entry: entry, Use: use))).ToArray();
            if (formulas.Length != 0) {
                source.AppendLine("    /// <summary>Enumerates each entry's shared formulas with the facet that names each, in encoding order: the");
                source.AppendLine("    /// readable lowering (SdfFormulaTypesetting) reads the catalogue through it, so it lists exactly what the readers lower.</summary>");
                source.AppendLine($"    internal static global::System.Collections.Generic.IEnumerable<({discriminator} Value, string Facet, SdfFormula Formula)> FormulaUses() {{");
                foreach (var (entry, use) in formulas) {
                    source.AppendLine($"        yield return ({discriminator}.{entry.Name}, \"{use.Property}\", SdfFieldFormulas.{use.Field});");
                }
                source.AppendLine("    }");
                source.AppendLine("    /// <summary>Lowers the catalogue's shared formulas to shader functions.</summary>");
                source.AppendLine("    public static string GenerateFormulasHlsl() => SdfFormula.EmitAll(true,");
                source.AppendLine("        " + string.Join(", ", formulas.Select(static item => "SdfFieldFormulas." + item.Use.Field).Distinct()) + ");");
                source.AppendLine("    /// <summary>Lowers the catalogue's shared formulas to the gradient walk's dual overloads.</summary>");
                source.AppendLine("    public static string GenerateDualFormulasHlsl() => SdfFormula.EmitAllDual(");
                source.AppendLine("        " + string.Join(", ", formulas.Select(static item => "SdfFieldFormulas." + item.Use.Field).Distinct()) + ");");
            }
            source.AppendLine("}");
            context.AddSource(catalogue + ".g.cs", source.ToString());
            if (formulas.Length != 0) {
                EmitFormulaEvaluator(context, catalogue, discriminator, formulas.Select(static item => (item.Entry, item.Use.Property, Formula: GetFormula(item.Use.Field))).ToArray());
            }
        }
    }

    // The blend catalogue: SdfBlendOp with a member per cell, and the readers' dispatch over each cell's formula, winner
    // and pop operand.
    private static void EmitBlends(SourceProductionContext context, string catalogue) {
        var cells = ((SdfBlendCell[])typeof(SdfFieldFormulas).GetField("BlendCells", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!)
            .OrderBy(static cell => cell.Id).ToArray();
        var source = new StringBuilder("// <auto-generated/>\nnamespace Puck.SignedDistance;\n\n");

        source.AppendLine("/// <summary>A field blend, which composes a candidate into the running field: a role (<see cref=\"SdfBlendRole\"/>)");
        source.AppendLine("/// read through a seam profile, or a composition with one role. <see cref=\"SdfFieldBlends\"/> derives every facet.</summary>");
        source.AppendLine("public enum SdfBlendOp : uint {");
        foreach (var cell in cells) {
            source.AppendLine($"    /// <summary>{System.Security.SecurityElement.Escape(cell.Summary)}</summary>");
            source.AppendLine($"    {cell.Name} = {cell.Id.ToString(CultureInfo.InvariantCulture)},");
        }
        source.AppendLine("}");
        source.AppendLine();
        source.AppendLine($"public static partial class {catalogue} {{");
        source.AppendLine($"    internal static bool Contains(SdfBlendOp value) => value is {string.Join(" or ", cells.Select(static cell => "SdfBlendOp." + cell.Name))};");
        source.AppendLine("}");
        context.AddSource(catalogue + ".g.cs", source.ToString());

        Entry EntryOf(SdfBlendCell cell) => new(
            catalogue, cell.Name, cell.Id, "SdfBlendOp", true, "", "", ImmutableArray<Facet>.Empty, ImmutableArray<string>.Empty,
            ImmutableArray<FormulaUse>.Empty, null, null, null
        );
        var formulas = cells.SelectMany(cell => new[] { (EntryOf(cell), "Formula", cell.Formula), (EntryOf(cell), "Winner", cell.Winner) }
            .Concat(cell.Operand is { } operand ? [(EntryOf(cell), "Operand", operand)] : [])).ToArray();

        EmitFormulaEvaluator(context, catalogue, "SdfBlendOp", formulas);
    }

    // The C# readers' side of each catalogue's formulas: the dispatch each walk calls, then the formulas, once for the
    // fixed-point reader and once for the wide one (SdfFormula's wide lowering), which overloads the same names over
    // its own carriers and reads no material.
    private static void EmitFormulaEvaluator(SourceProductionContext context, string catalogue, string discriminator, (Entry Entry, string Property, SdfFormula Formula)[] formulas) {
        var source = new StringBuilder("// <auto-generated/>\nusing System.Runtime.CompilerServices;\nusing Puck.Maths;\n\nnamespace Puck.SignedDistance.Queries;\n\npublic sealed partial class SdfFieldEvaluator {\n");
        // An op's point map moves the point; its field edit maps the running distance, unless it reads a weight (a relief,
        // which each walk calls by name). A scalar op formula that reads no running distance (a lane erosion's amount) is
        // neither, and is called by name too.
        static bool MapsPoint(SdfFormula formula) => formula.ResultType == SdfFormulaType.Vector3;
        static bool EditsField(SdfFormula formula) => formula.ResultType == SdfFormulaType.Scalar && formula.FixedState("distance").Any() && !formula.FixedState("weight").Any();

        foreach (var wide in new[] { false, true }) {
            var held = formulas.Where(item => !wide || item.Formula.Widens).ToArray();
            string Carried(string signature) => wide
                ? SdfFormula.Widen(signature).Replace("CompiledInstruction", "WideOperands").Replace(", ref PowerWork powerWork", "")
                : signature;
            string Dispatch(SdfFormula formula) => wide ? formula.DispatchWide() : formula.Dispatch(shader: false);
            void Switch(string signature, string subject, string property, string fallback, Func<SdfFormula, bool>? admits = null) {
                var modifier = discriminator == "SdfShapeType" ? "" : "static ";
                source.AppendLine($"    private {modifier}{Carried(signature)} => {subject} switch {{");
                foreach (var (entry, _, formula) in held.Where(item => item.Property == property && admits?.Invoke(item.Formula) != false)) {
                    source.AppendLine($"        {discriminator}.{entry.Name} => {Dispatch(formula)},");
                }
                source.AppendLine($"        _ => {fallback},");
                source.AppendLine("    };");
            }

            switch (discriminator) {
                case "SdfShapeType":
                    // A shape without a formula is a target escape: its point reader is hand-written
                    // (EvaluateShapeEscape), as is its shader action.
                    Switch("FixedQ4816 EvaluateShape(in CompiledInstruction instruction, FixedVector3 p, ref PowerWork powerWork)", "((SdfShapeType)instruction.Shape)", "Formula",
                        "EvaluateShapeEscape(instruction: instruction, p: p)");
                    break;
                case "SdfBlendOp":
                    // operand is a scope pop's own lane (PopOperand), zero at a shape's join.
                    Switch("FixedQ4816 BlendShape(FixedQ4816 current, FixedQ4816 candidate, uint blend, FixedQ4816 smoothRadius, FixedQ4816 operand)", "((SdfBlendOp)blend)", "Formula",
                        "throw new global::System.ArgumentOutOfRangeException(nameof(blend), blend, \"No field blend formula for this value.\")");
                    if (!wide) {
                        Switch("bool CandidateWins(FixedQ4816 current, FixedQ4816 candidate, uint blend, FixedQ4816 smoothRadius, FixedQ4816 operand)", "((SdfBlendOp)blend)", "Winner",
                            "throw new global::System.ArgumentOutOfRangeException(nameof(blend), blend, \"No material winner for this value.\")");
                    }
                    // A stairs pop carries its step count in Data1.z; a blend with an operand formula computes its own.
                    Switch("FixedQ4816 PopOperand(in CompiledInstruction instruction)", "((SdfBlendOp)instruction.Blend)", "Operand", "instruction.Data1Z");
                    break;
                case "SdfOp":
                    // Each op's formula bound to its instruction's lanes, taking the walk state it reads: its point map or
                    // field edit, its distance factor, its fold's material key, or its skip of the shape after it.
                    foreach (var (entry, property, formula) in held) {
                        var suffix = property switch {
                            "DistanceFormula" => "Distance",
                            "MaterialFormula" => "Material",
                            "SkipFormula" => "Skip",
                            _ => MapsPoint(formula) ? "Point" : "Field",
                        };
                        var type = formula.ResultType switch {
                            SdfFormulaType.Vector3 => "FixedVector3",
                            SdfFormulaType.Condition => "bool",
                            _ => "FixedQ4816",
                        };
                        var state = string.Concat(formula.FixedState("p", "distance", "distanceScale", "weight").Select(static item => $", {item.Type} {item.Name}"));
                        source.AppendLine("    [MethodImpl(MethodImplOptions.AggressiveInlining)]");
                        source.AppendLine("    private static " + Carried($"{type} {entry.Name}{suffix}(in CompiledInstruction instruction{state})") + $" => {Dispatch(formula)};");
                    }
                    // The walk's dispatch for the ops it does not name itself. A field op that reads more than the
                    // point and the running distance (a relief's mask weight) is called by name.
                    var unvalidated = "throw new global::System.Diagnostics.UnreachableException(\"The walk dispatched an op that has no formula of this kind.\")";
                    Switch("FixedVector3 MapPoint(in CompiledInstruction instruction, FixedVector3 p)", "instruction.Op", "Formula", unvalidated, MapsPoint);
                    Switch("FixedQ4816 EditField(in CompiledInstruction instruction, FixedVector3 p, FixedQ4816 distance)", "instruction.Op", "Formula", unvalidated, EditsField);
                    // The factor an op's distance formula puts on the distances read through it (a MapScaled op's, after
                    // its MapPoint); an op without one leaves the scale as it is. A factor read at the point the op maps (a
                    // log sphere's shell) is called by name, before the map.
                    Switch("FixedQ4816 MapDistance(in CompiledInstruction instruction, FixedQ4816 distanceScale)", "instruction.Op", "DistanceFormula", "distanceScale",
                        static formula => !formula.FixedState("p").Any());
                    break;
            }
            var lowered = held.Select(static item => item.Formula).ToArray();
            source.Append(wide ? SdfFormula.EmitAllWide(lowered) : SdfFormula.EmitAll(false, lowered));
        }

        // The gradient reader's side: each formula's fixed-point dual (SdfFormula's dual lowering over FixedGradient), and
        // a dispatch over the entries that have one; an entry without one answers DualUncovered, and the walk that met it
        // takes the stencil.
        var duals = SdfFormula.EmitAllFixedDual(out var covered, formulas.Select(static item => item.Formula).Distinct().ToArray());
        void DualSwitch(string signature, string subject, string property, string fallback, Func<SdfFormula, bool>? admits = null) {
            var modifier = discriminator == "SdfShapeType" ? "" : "static ";
            source.AppendLine($"    private {modifier}{signature} => {subject} switch {{");
            foreach (var (entry, _, formula) in formulas.Where(item => item.Property == property && covered.Contains(item.Formula) && admits?.Invoke(item.Formula) != false)) {
                source.AppendLine($"        {discriminator}.{entry.Name} => {formula.Dispatch(shader: false)},");
            }
            source.AppendLine($"        _ => {fallback},");
            source.AppendLine("    };");
        }
        switch (discriminator) {
            case "SdfShapeType":
                DualSwitch("FixedGradient EvaluateShape(in CompiledInstruction instruction, FixedGradient3 p, FixedQ4816 spacing, ref PowerWork powerWork)", "((SdfShapeType)instruction.Shape)", "Formula",
                    "EvaluateShapeEscape(instruction: in instruction, p: p, spacing: spacing)");
                break;
            case "SdfBlendOp":
                DualSwitch("FixedGradient BlendShape(FixedGradient current, FixedGradient candidate, uint blend, FixedQ4816 smoothRadius, FixedQ4816 operand)", "((SdfBlendOp)blend)", "Formula", "DualUncovered()");
                break;
            case "SdfOp":
                DualSwitch("FixedGradient3 MapPoint(in CompiledInstruction instruction, FixedGradient3 p)", "instruction.Op", "Formula", "DualUncoveredPoint()", MapsPoint);
                DualSwitch("FixedGradient EditField(in CompiledInstruction instruction, FixedGradient3 p, FixedGradient distance)", "instruction.Op", "Formula", "DualUncovered()", EditsField);
                // An op formula neither dispatch takes (a relief, which reads a weight; a lane erosion's amount) is called by
                // name, as the point walk calls it.
                foreach (var (entry, _, formula) in formulas.Where(item => item.Property == "Formula" && covered.Contains(item.Formula) && !MapsPoint(item.Formula) && !EditsField(item.Formula))) {
                    var dispatch = formula.Dispatch(shader: false);
                    var state = string.Concat(formula.FixedState("p", "distance", "weight").Select(static item => ", " + (item.Name switch { "p" => "FixedGradient3", "distance" or "weight" => "FixedGradient", _ => item.Type }) + " " + item.Name));
                    var work = dispatch.Contains("ref powerWork") ? ", ref PowerWork powerWork" : "";
                    source.AppendLine($"    private static FixedGradient {entry.Name}Field(in CompiledInstruction instruction{state}{work}) => {dispatch};");
                }
                break;
        }
        source.Append(duals);

        // The box walk's side: each formula's affine overload (SdfFormula's affine lowering over FixedAffineForm), and a
        // dispatch over the entries that have one; an entry without one answers the unbounded form, and the box walk
        // takes its interval rule there. Each dispatch comes twice: over the instruction's raws, and over its parameter
        // enclosures (the Enclosed dispatches, SdfFormula's THE ENCLOSED READING) for an instruction whose floats lie off
        // the raw grid.
        var affines = SdfFormula.EmitAllFixedAffine(out var affineCovered, out var affineEnclosed, formulas.Select(static item => item.Formula).Distinct().ToArray());
        void AffineSwitch(string signature, string subject, string property, string fallback, bool enclosed, Func<SdfFormula, bool>? admits = null) {
            var held = (enclosed ? affineEnclosed : affineCovered);
            source.AppendLine($"    private static {signature} => {subject} switch {{");
            foreach (var (entry, _, formula) in formulas.Where(item => item.Property == property && held.Contains(item.Formula) && admits?.Invoke(item.Formula) != false)) {
                source.AppendLine($"        {discriminator}.{entry.Name} => {(enclosed ? formula.DispatchEnclosed() : formula.Dispatch(shader: false))},");
            }
            source.AppendLine($"        _ => {fallback},");
            source.AppendLine("    };");
        }
        switch (discriminator) {
            case "SdfShapeType":
                foreach (var enclosed in new[] { false, true }) {
                    AffineSwitch($"FixedAffineForm EvaluateShape{(enclosed ? "Enclosed" : "")}(in CompiledInstruction instruction, FixedAffineForm3 p, ref PowerWork powerWork)", "((SdfShapeType)instruction.Shape)", "Formula", "FixedAffineForm.Entire", enclosed);
                }
                break;
            case "SdfBlendOp":
                AffineSwitch("FixedAffineForm BlendShape(FixedAffineForm current, FixedAffineForm candidate, uint blend, FixedQ4816 smoothRadius, FixedQ4816 operand)", "((SdfBlendOp)blend)", "Formula", "FixedAffineForm.Entire", enclosed: false);
                AffineSwitch("FixedAffineForm BlendShapeEnclosed(FixedAffineForm current, FixedAffineForm candidate, uint blend, FixedAffineForm smoothRadius, FixedAffineForm operand)", "((SdfBlendOp)blend)", "Formula", "FixedAffineForm.Entire", enclosed: true);
                // PopOperand over the enclosures: a stairs pop's step count in Data1.z, or the blend's operand formula.
                AffineSwitch("FixedAffineForm PopOperandEnclosed(in CompiledInstruction instruction)", "((SdfBlendOp)instruction.Blend)", "Operand", "FixedAffineForm.FromInterval(interval: instruction.Bounds1Z)", enclosed: true);
                break;
            case "SdfOp":
                foreach (var enclosed in new[] { false, true }) {
                    var suffix = (enclosed ? "Enclosed" : "");
                    AffineSwitch($"FixedAffineForm3 MapPoint{suffix}(in CompiledInstruction instruction, FixedAffineForm3 p)", "instruction.Op", "Formula", "AffineEntirePoint", enclosed, MapsPoint);
                    AffineSwitch($"FixedAffineForm EditField{suffix}(in CompiledInstruction instruction, FixedAffineForm3 p, FixedAffineForm distance)", "instruction.Op", "Formula", "FixedAffineForm.Entire", enclosed, EditsField);
                }
                break;
        }
        source.Append(affines);

        // The box walk's interval side: every formula over intervals (SdfFormula's interval lowering), and a dispatch over
        // the entries that have one, each lane its enclosure. A blend's cell, which the walk intersects with a monotone
        // profile's corners, and a pop's operand; a shape's field; an op's point map and field edit. A blend cell the
        // lowering cannot reach is refused at build time, since its bounds would be unbounded; a shape or an op without
        // one answers the unbounded interval here, and the box walk keeps its own rule for it.
        var intervals = SdfFormula.EmitAllFixedInterval(out var intervalCovered, formulas.Select(static item => item.Formula).Distinct().ToArray());
        foreach (var (entry, _, formula) in formulas.Where(static item => item.Property == "Formula")) {
            if ((entry.Lowered is { } lowered) && !intervalCovered.Contains(formula)) {
                context.ReportDiagnostic(Diagnostic.Create(UnloweredRule, lowered, entry.Name));
            }
        }
        void IntervalSwitch(string signature, string subject, string fallback, Func<SdfFormula, bool> admits) {
            source.AppendLine($"    private static {signature} => {subject} switch {{");
            foreach (var (entry, _, formula) in formulas.Where(item => item.Property == "Formula" && intervalCovered.Contains(item.Formula) && admits(item.Formula))) {
                source.AppendLine($"        {discriminator}.{entry.Name} => {formula.DispatchInterval()},");
            }
            source.AppendLine($"        _ => {fallback},");
            source.AppendLine("    };");
        }
        switch (discriminator) {
            case "SdfShapeType":
                IntervalSwitch("FixedInterval EvaluateShapeInterval(in CompiledInstruction instruction, IntervalVector3 p)", "((SdfShapeType)instruction.Shape)", "FixedInterval.Entire", static _ => true);
                break;
            case "SdfBlendOp":
                source.AppendLine("    private static FixedInterval BlendShapeInterval(FixedInterval current, FixedInterval candidate, uint blend, FixedInterval smoothRadius, FixedInterval operand) => ((SdfBlendOp)blend) switch {");
                foreach (var (entry, _, formula) in formulas.Where(static item => item.Property == "Formula")) {
                    if (intervalCovered.Contains(formula)) {
                        source.AppendLine($"        SdfBlendOp.{entry.Name} => {formula.Dispatch(shader: false)},");
                    } else {
                        context.ReportDiagnostic(Diagnostic.Create(UnboundedBlend, Location.None, entry.Name));
                    }
                }
                source.AppendLine("        _ => FixedInterval.Entire,");
                source.AppendLine("    };");
                source.AppendLine("    private static FixedInterval PopOperandInterval(in CompiledInstruction instruction) => ((SdfBlendOp)instruction.Blend) switch {");
                foreach (var (entry, _, formula) in formulas.Where(item => item.Property == "Operand" && intervalCovered.Contains(item.Formula))) {
                    source.AppendLine($"        SdfBlendOp.{entry.Name} => {formula.DispatchInterval()},");
                }
                source.AppendLine("        _ => instruction.Bounds1Z,");
                source.AppendLine("    };");
                break;
            case "SdfOp":
                IntervalSwitch("IntervalVector3 MapPointInterval(in CompiledInstruction instruction, IntervalVector3 p)", "instruction.Op", "IntervalEntirePoint", MapsPoint);
                IntervalSwitch("FixedInterval EditFieldInterval(in CompiledInstruction instruction, IntervalVector3 p, FixedInterval distance)", "instruction.Op", "FixedInterval.Entire", EditsField);
                break;
        }
        source.Append(intervals);
        source.AppendLine("}");
        context.AddSource(catalogue + ".Formulas.g.cs", source.ToString());
    }

    private static SdfFormula GetFormula(string name) =>
        (SdfFormula)typeof(SdfFieldFormulas).GetField(name, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;

    private sealed record Entry(
        string Catalogue, string Name, int Id, string Discriminator, bool Unsigned, string CatalogueDocumentation,
        string Documentation, ImmutableArray<Facet> Facets, ImmutableArray<string> Shaders, ImmutableArray<FormulaUse> Formulas, Location? InvalidFormula,
        Location? ReaderMismatch, Location? Lowered
    );
    private sealed record Facet(string Name, string Type, string? Constant, Location Location);
    // An entry's property that names a shared formula, and the SdfFieldFormulas field it names.
    private sealed record FormulaUse(string Property, string Field);
    // A struct a formula machine completes: its namespace and name, and the SdfFieldFormulas field it names.
    private sealed record Machine(string Namespace, string Struct, string Definition, Location Location);
}
