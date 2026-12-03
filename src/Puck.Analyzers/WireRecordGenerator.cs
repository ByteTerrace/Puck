using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Puck.Analyzers;

/// <summary>Writes the wire codec of every <c>[WireRecord]</c> type from the type's own declaration, so a record's
/// writer, reader, exact sizer, content comparison and delta codec cannot disagree about a member: each is produced from
/// the one member list. Members are written in declaration order; booleans that stand together share bytes; every
/// enum is validated on read; every string and collection carries a cap the writer and the reader both enforce; a
/// record of only 64-bit lanes is copied as one block.</summary>
/// <remarks>The model handed between pipeline steps is the generated text and its diagnostics, both value-equal, so an
/// edit that leaves a record's text unchanged does not rerun the output step. What refuses to build: a member with no
/// form (<c>WIRE001</c>), a string or collection with no cap (<c>WIRE002</c>), a union case with no tag or a repeated
/// tag (<c>WIRE003</c>), a record that is not partial or is generic (<c>WIRE004</c>), and a declaration the generator
/// cannot resolve (<c>WIRE005</c>).</remarks>
[Generator(LanguageNames.CSharp)]
public sealed class WireRecordGenerator : IIncrementalGenerator {
    private const string Namespace = "Puck.Networking";
    private const string RecordAttribute = Namespace + ".WireRecordAttribute";
    private const string Category = "Puck.Wire";
    private const string Support = "global::Puck.Networking.WireRecordSupport";
    private const string Refusal = "global::Puck.Networking.WireRefusal";

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>WIRE001: a member has no wire form and is neither local nor derived.</summary>
    public static readonly DiagnosticDescriptor NoForm = new(
        id: "WIRE001",
        title: "A wire record member must have a wire form",
        messageFormat: "'{0}' of wire record '{1}' has type '{2}', which has no wire form: make it a [WireRecord], declare its [WireLeaf] or [WireShape], or classify the member [WireLocal] or [WireDerived]",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    /// <summary>WIRE002: a string or collection member has no cap.</summary>
    public static readonly DiagnosticDescriptor NoCap = new(
        id: "WIRE002",
        title: "A wire string or collection must have a cap",
        messageFormat: "'{0}' of wire record '{1}' is a string or collection with no cap: declare [WireCap] or [WireCount]",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    /// <summary>WIRE003: a union case has no tag, repeats a tag, or is not a wire record.</summary>
    public static readonly DiagnosticDescriptor BadCase = new(
        id: "WIRE003",
        title: "A wire union case must carry its own tag",
        messageFormat: "case '{0}' of wire union '{1}' {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    /// <summary>WIRE004: a wire record is not partial, or is generic.</summary>
    public static readonly DiagnosticDescriptor NotPartial = new(
        id: "WIRE004",
        title: "A wire record must be a non-generic partial type",
        messageFormat: "wire record '{0}' must be a non-generic partial type, and every type that contains it partial",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    /// <summary>WIRE005: a declaration names something the generator cannot resolve.</summary>
    public static readonly DiagnosticDescriptor BadDeclaration = new(
        id: "WIRE005",
        title: "A wire declaration must resolve",
        messageFormat: "'{0}' of wire record '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly ImmutableArray<DiagnosticDescriptor> Descriptors = [NoForm, NoCap, BadCase, NotPartial, BadDeclaration];

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context) {
        var records = context.SyntaxProvider.ForAttributeWithMetadataName(
            fullyQualifiedMetadataName: RecordAttribute,
            predicate: static (node, _) => node is TypeDeclarationSyntax,
            transform: static (record, cancellationToken) => Build(record, cancellationToken)
        );

        context.RegisterSourceOutput(records, static (output, generated) => {
            foreach (var problem in generated.Problems) {
                output.ReportDiagnostic(Diagnostic.Create(
                    Descriptors[problem.Rule],
                    Location.Create(problem.Path, problem.Span, problem.Lines),
                    problem.Arguments.ToArray<object>()
                ));
            }
            if (generated.Source is { } source) {
                output.AddSource(generated.Hint, source);
            }
        });
    }

    private static Generated Build(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken) {
        var type = (INamedTypeSymbol)context.TargetSymbol;
        var builder = new Builder(context.SemanticModel.Compilation, quiet: false);
        var hint = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", string.Empty).Replace('<', '_').Replace('>', '_') + ".Wire.g.cs";
        string? source = null;

        cancellationToken.ThrowIfCancellationRequested();
        if (builder.RequirePartial(type)) {
            source = builder.Emit(type);
        }
        return new Generated(hint, source, new EquatableArray<Problem>([.. builder.Problems]));
    }

    private sealed record Generated(string Hint, string? Source, EquatableArray<Problem> Problems);
    private sealed record Problem(int Rule, string Path, TextSpan Span, LinePositionSpan Lines, EquatableArray<string> Arguments);

    private readonly struct EquatableArray<T>(T[] items) : IEquatable<EquatableArray<T>> where T : IEquatable<T> {
        private readonly T[] m_items = items;

        public T[] Items => (m_items ?? []);

        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)Items).GetEnumerator();
        public TObject[] ToArray<TObject>() where TObject : class => [.. Items.Cast<TObject>()];
        public bool Equals(EquatableArray<T> other) => Items.AsSpan().SequenceEqual(other.Items);
        public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);
        public override int GetHashCode() {
            var hash = 17;

            foreach (var item in Items) { hash = unchecked((hash * 31) + item.GetHashCode()); }
            return hash;
        }
    }

    private enum MemberKind { Sent, Local, Derived }
    private enum CollectionKind { Array, Memory, Immutable, List }
    private enum DeltaForm { Replace, Difference }

    private sealed class Member(string name, ITypeSymbol type, ISymbol symbol, IParameterSymbol? parameter) {
        public string Name { get; } = name;
        public ITypeSymbol Type { get; } = type;
        public ISymbol Symbol { get; } = symbol;
        public IParameterSymbol? Parameter { get; } = parameter;
        public MemberKind Kind { get; set; }
        public string? DerivedMethod { get; set; }
        public Form Form { get; set; } = Form.None;
        public bool SharesMask { get; set; }
        public DeltaForm Delta { get; set; }
        public string Field { get; set; } = string.Empty;
    }
    private sealed class Shape(ITypeSymbol type, List<Member> members, bool positional, bool tuple) {
        public ITypeSymbol Type { get; } = type;
        public List<Member> Members { get; } = members;
        public bool Positional { get; } = positional;
        public bool Tuple { get; } = tuple;
        public IEnumerable<Member> Sent => Members.Where(static member => member.Kind == MemberKind.Sent);
    }

    // A member's wire form. MinBytes is the fewest bytes a value takes; FixedBytes the bytes every value takes, or -1.
    private abstract class Form {
        public static Form None { get; } = new Scalar("", "", "", 0);
        public abstract int MinBytes { get; }
        public virtual int FixedBytes => MinBytes;
    }
    private sealed class Scalar(string type, string write, string read, int bytes) : Form {
        public string Type { get; } = type;
        public string Write { get; } = write;
        public string Read { get; } = read;
        public int Bytes { get; } = bytes;
        public override int MinBytes => Bytes;
    }
    private sealed class Bool : Form {
        public static Bool Instance { get; } = new();
        public override int MinBytes => 1;
    }
    private sealed class Fixed(int lanes) : Form {
        public int Lanes { get; } = lanes;
        public override int MinBytes => Lanes * 8;
    }
    private sealed class Presentation(string write, string read, int bytes) : Form {
        public string Write { get; } = write;
        public string Read { get; } = read;
        public override int MinBytes => bytes;
    }
    private sealed class EnumForm(string type, Scalar underlying, string valid) : Form {
        public string Type { get; } = type;
        public Scalar Underlying { get; } = underlying;
        // A predicate over "{0}", the value cast to the underlying type.
        public string Valid { get; } = valid;
        public override int MinBytes => Underlying.Bytes;
    }
    private sealed class StringForm(int cap) : Form {
        public int Cap { get; } = cap;
        public override int MinBytes => 2;
        public override int FixedBytes => -1;
    }
    private sealed class Optional(Form inner, string type) : Form {
        public Form Inner { get; } = inner;
        public string Type { get; } = type;
        public override int MinBytes => 1;
        public override int FixedBytes => -1;
    }
    private sealed class Nested(string type, int minBytes, int fixedBytes) : Form {
        public string Type { get; } = type;
        public override int MinBytes => minBytes;
        public override int FixedBytes => fixedBytes;
    }
    private sealed class Inline(Shape shape) : Form {
        public Shape Shape { get; } = shape;
        public override int MinBytes => MembersMin(Shape.Sent.ToList());
        public override int FixedBytes => MembersFixed(Shape.Sent.ToList());
    }
    private sealed class Collection(CollectionKind kind, Form element, string elementType, int cap, int exact) : Form {
        public CollectionKind Kind { get; } = kind;
        public Form Element { get; } = element;
        public string ElementType { get; } = elementType;
        public int Cap { get; } = cap;
        public int Exact { get; } = exact;
        public override int MinBytes => (Exact < 0) ? 4 : ElementBytes(Element, Exact, min: true);
        public override int FixedBytes => ((Exact >= 0) && (Element.FixedBytes >= 0)) ? ElementBytes(Element, Exact, min: false) : -1;
    }
    private sealed class InlineArray(Form element, string type, string elementType, int count) : Form {
        public Form Element { get; } = element;
        public string Type { get; } = type;
        public string ElementType { get; } = elementType;
        public int Count { get; } = count;
        public override int MinBytes => ElementBytes(Element, Count, min: true);
        public override int FixedBytes => (Element.FixedBytes >= 0) ? ElementBytes(Element, Count, min: false) : -1;
    }
    private sealed class Leaf(string write, string read, bool readTakesField, string type) : Form {
        public string Write { get; } = write;
        public string Read { get; } = read;
        public bool ReadTakesField { get; } = readTakesField;
        public string Type { get; } = type;
        public override int MinBytes => 0;
        public override int FixedBytes => -1;
    }
    private sealed class Checked(Form inner, string predicate) : Form {
        public Form Inner { get; } = inner;
        public string Predicate { get; } = predicate;
        public override int MinBytes => Inner.MinBytes;
        public override int FixedBytes => Inner.FixedBytes;
    }

    // Bytes a run of elements takes: booleans pack eight to a byte.
    private static int ElementBytes(Form element, int count, bool min) => (element is Bool)
        ? ((count + 7) / 8)
        : (count * (min ? element.MinBytes : element.FixedBytes));
    private static int MembersMin(List<Member> sent) => Runs(sent).Sum(static run => run.Bools ? ((run.Members.Count + 7) / 8) : run.Members[0].Form.MinBytes);
    private static int MembersFixed(List<Member> sent) {
        var total = 0;

        foreach (var run in Runs(sent)) {
            if (run.Bools) {
                total += (run.Members.Count + 7) / 8;
                continue;
            }
            var bytes = run.Members[0].Form.FixedBytes;

            if (bytes < 0) { return -1; }
            total += bytes;
        }
        return total;
    }
    // Members in wire order, each alone or in a run of at most eight adjacent booleans that share one byte.
    private static List<(bool Bools, List<Member> Members)> Runs(List<Member> sent) {
        var runs = new List<(bool Bools, List<Member> Members)>();

        foreach (var member in sent) {
            if ((member.Form is Bool) && (runs.Count > 0) && runs[runs.Count - 1].Bools && (runs[runs.Count - 1].Members.Count < 8)) {
                runs[runs.Count - 1].Members.Add(member);
            } else {
                runs.Add((member.Form is Bool, [member]));
            }
        }
        return runs;
    }

    private sealed class Builder(Compilation compilation, bool quiet, Dictionary<ITypeSymbol, Form?>? nested = null) {
        private readonly Dictionary<ITypeSymbol, Form?> m_nested = nested ?? new(SymbolEqualityComparer.Default);
        private int m_next;
        private Dictionary<ITypeSymbol, AttributeData>? m_leaves;
        private HashSet<ITypeSymbol>? m_shapes;

        public List<Problem> Problems { get; } = [];

        private string Local(string stem) => "w_" + stem + (m_next++).ToString(CultureInfo.InvariantCulture);

        private void Report(DiagnosticDescriptor rule, ISymbol? at, params string[] arguments) {
            if (quiet) { return; }

            var location = at?.Locations.FirstOrDefault(static location => location.IsInSource);

            if (location is null) { return; }
            Problems.Add(new Problem(Descriptors.IndexOf(rule), location.SourceTree!.FilePath, location.SourceSpan, location.GetLineSpan().Span, new EquatableArray<string>(arguments)));
        }

        private Dictionary<ITypeSymbol, AttributeData> AssemblyLeaves() {
            if (m_leaves is null) {
                m_leaves = new(SymbolEqualityComparer.Default);
                m_shapes = new(SymbolEqualityComparer.Default);
                foreach (var attribute in compilation.Assembly.GetAttributes()) {
                    var name = attribute.AttributeClass?.ToDisplayString();

                    if ((name == Namespace + ".WireLeafAttribute") && (attribute.ConstructorArguments.Length == 4) && (attribute.ConstructorArguments[0].Value is ITypeSymbol leaf)) {
                        m_leaves[leaf] = attribute;
                    } else if ((name == Namespace + ".WireShapeAttribute") && (attribute.ConstructorArguments[0].Value is ITypeSymbol shape)) {
                        m_shapes.Add(shape);
                    }
                }
            }
            return m_leaves;
        }
        private bool IsShape(ITypeSymbol type) {
            AssemblyLeaves();
            return m_shapes!.Contains(type.OriginalDefinition);
        }

        private static AttributeData? Attribute(ISymbol? symbol, string name) =>
            symbol?.GetAttributes().FirstOrDefault(attribute => attribute.AttributeClass?.ToDisplayString() == Namespace + "." + name);
        private static AttributeData? Attribute(Member member, string name) => Attribute(member.Parameter, name) ?? Attribute(member.Symbol, name);
        private static bool IsRecordType(ITypeSymbol type) => Attribute(type, "WireRecordAttribute") is not null;
        private static string Name(ITypeSymbol type) => type.ToDisplayString(TypeFormat);

        public bool RequirePartial(INamedTypeSymbol type) {
            for (var current = type; current is not null; current = current.ContainingType) {
                var partial = current.DeclaringSyntaxReferences.Any(static reference => reference.GetSyntax() is TypeDeclarationSyntax declaration && declaration.Modifiers.Any(static modifier => modifier.Text == "partial"));

                if (!partial || current.IsGenericType) {
                    Report(NotPartial, type, type.Name);
                    return false;
                }
            }
            return true;
        }

        // ---- shapes ----

        private Shape? ResolveShape(INamedTypeSymbol type) {
            if (type.IsTupleType) {
                var elements = type.TupleElements.Select(element => new Member(element.Name, element.Type, element, null)).ToList();
                var tuple = new Shape(type, elements, positional: false, tuple: true);

                foreach (var member in elements) { Classify(member, type); }
                return tuple;
            }

            var constructor = (type.IsRecord || IsShape(type)) ? PrimaryConstructor(type) : null;
            var members = new List<Member>();

            if ((constructor is null) && IsShape(type)) {
                Report(BadDeclaration, type, type.Name, type.Name, "a [WireShape] type must be a positional record");
                return null;
            }
            if (constructor is not null) {
                var properties = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

                foreach (var parameter in constructor.Parameters) {
                    var property = type.GetMembers(parameter.Name).OfType<IPropertySymbol>().First(static property => !property.IsStatic);

                    properties.Add(property);
                    members.Add(new Member(parameter.Name, parameter.Type, property, parameter));
                }
                // State a positional record holds outside its constructor is a member the definition has not mentioned.
                foreach (var field in type.GetMembers().OfType<IFieldSymbol>().Where(static field => !field.IsStatic && !field.IsConst && field.Locations.Any(static location => location.IsInSource))) {
                    var owner = (ISymbol?)field.AssociatedSymbol ?? field;

                    if (!properties.Contains(owner) && (Attribute(owner, "WireLocalAttribute") is null)) {
                        Report(NoForm, owner, owner.Name, type.Name, field.Type.ToDisplayString());
                    }
                }
            } else {
                foreach (var symbol in type.GetMembers()) {
                    if (symbol is IFieldSymbol { IsStatic: false, IsConst: false } field) {
                        if (field.AssociatedSymbol is IPropertySymbol property) {
                            members.Add(new Member(property.Name, property.Type, property, null));
                        } else if (!field.IsImplicitlyDeclared) {
                            members.Add(new Member(field.Name, field.Type, field, null));
                        }
                    }
                }
            }

            var shape = new Shape(type, members, positional: constructor is not null, tuple: false);

            foreach (var member in members) { Classify(member, type); }
            return shape;
        }
        private static IMethodSymbol? PrimaryConstructor(INamedTypeSymbol type) => type.InstanceConstructors
            .Where(constructor => (constructor.Parameters.Length > 0) &&
                !((constructor.Parameters.Length == 1) && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, type)) &&
                constructor.Parameters.All(parameter => type.GetMembers(parameter.Name).OfType<IPropertySymbol>().Any(property => !property.IsStatic && SymbolEqualityComparer.Default.Equals(property.Type, parameter.Type))))
            .OrderByDescending(static constructor => constructor.Parameters.Length)
            .FirstOrDefault();

        private void Classify(Member member, INamedTypeSymbol owner) {
            member.Field = owner.Name + "." + member.Name;
            if (Attribute(member, "WireLocalAttribute") is not null) {
                member.Kind = MemberKind.Local;
                return;
            }
            if (Attribute(member, "WireDerivedAttribute") is { } derived) {
                member.Kind = MemberKind.Derived;
                member.DerivedMethod = derived.ConstructorArguments[0].Value as string;
                if (owner.GetMembers(member.DerivedMethod ?? string.Empty).OfType<IMethodSymbol>().FirstOrDefault(static method => method.IsStatic) is null) {
                    Report(BadDeclaration, member.Symbol, member.Name, owner.Name, $"no static method '{member.DerivedMethod}' rebuilds it");
                }
                return;
            }
            member.SharesMask = Attribute(member, "WireSharesMaskAttribute") is not null;
            member.Form = Resolve(member.Type, member, owner) ?? Form.None;
            member.Delta = (member.Form is Fixed) ? DeltaForm.Difference : DeltaForm.Replace;
            if (Attribute(member, "WireDeltaAttribute") is { } delta) {
                member.Delta = ((byte)delta.ConstructorArguments[0].Value! == 1) ? DeltaForm.Difference : DeltaForm.Replace;
                if ((member.Delta == DeltaForm.Difference) && !((member.Form is Fixed) || (member.Form is Scalar { Bytes: <= 8, Read: not ("ReadSingle" or "ReadDouble") }))) {
                    Report(BadDeclaration, member.Symbol, member.Name, owner.Name, "only a fixed-point or integer member travels as a difference");
                    member.Delta = DeltaForm.Replace;
                }
            }
        }

        // ---- forms ----

        private Form? Resolve(ITypeSymbol type, Member? member, INamedTypeSymbol owner) {
            var form = ResolveUnchecked(type, member, owner);

            if ((form is not null) && (member is not null) && (Attribute(member, "WireCheckAttribute") is { } check)) {
                var host = check.ConstructorArguments[0].Value as ITypeSymbol;
                var method = check.ConstructorArguments[1].Value as string;

                if ((host is null) || !host.GetMembers(method ?? string.Empty).OfType<IMethodSymbol>().Any(static candidate => candidate.IsStatic && (candidate.Parameters.Length == 1))) {
                    Report(BadDeclaration, member.Symbol, member.Name, owner.Name, $"no static one-argument predicate '{method}' checks it");
                    return form;
                }
                return new Checked(form, Name(host) + "." + method);
            }
            return form;
        }
        private Form? ResolveUnchecked(ITypeSymbol type, Member? member, INamedTypeSymbol owner) {
            var memberLeaf = (member is null) ? null : Attribute(member, "WireLeafAttribute");

            if (memberLeaf is not null) {
                return MakeLeaf(memberLeaf, type, member, owner, codecIndex: 0);
            }

            var nullableValue = (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } wrapper) ? wrapper.TypeArguments[0] : null;
            var nullableReference = type.IsReferenceType && (type.NullableAnnotation == NullableAnnotation.Annotated);

            if ((nullableValue is not null) || nullableReference) {
                var underlying = nullableValue ?? type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);

                if (AssemblyLeaves().TryGetValue(underlying.OriginalDefinition, out var leafAttribute)) {
                    var leaf = MakeLeaf(leafAttribute, underlying, member, owner, codecIndex: 1);

                    if (leaf is null) { return null; }
                    if (LeafHandlesNull(leafAttribute, underlying)) {
                        return new Leaf(leaf.Write, leaf.Read, leaf.ReadTakesField, Name(type));
                    }
                    return new Optional(leaf, Name(type));
                }

                var inner = ResolveUnchecked(underlying, member, owner);

                return (inner is null) ? null : new Optional(inner, Name(type));
            }

            switch (type.SpecialType) {
                case SpecialType.System_Boolean: return Bool.Instance;
                case SpecialType.System_Byte: return new Scalar("byte", "WriteByte", "ReadByte", 1);
                case SpecialType.System_UInt16: return new Scalar("ushort", "WriteUInt16", "ReadUInt16", 2);
                case SpecialType.System_Int32: return new Scalar("int", "WriteInt32", "ReadInt32", 4);
                case SpecialType.System_UInt32: return new Scalar("uint", "WriteUInt32", "ReadUInt32", 4);
                case SpecialType.System_Int64: return new Scalar("long", "WriteInt64", "ReadInt64", 8);
                case SpecialType.System_UInt64: return new Scalar("ulong", "WriteUInt64", "ReadUInt64", 8);
                case SpecialType.System_Single: return new Scalar("float", "WriteSingle", "ReadSingle", 4);
                case SpecialType.System_Double: return new Scalar("double", "WriteDouble", "ReadDouble", 8);
                case SpecialType.System_String:
                    if ((member is not null) && (Attribute(member, "WireCapAttribute") is { } cap)) {
                        return new StringForm((int)cap.ConstructorArguments[0].Value!);
                    }
                    Report(NoCap, member?.Symbol ?? owner, member?.Name ?? owner.Name, owner.Name);
                    return null;
            }

            var full = type.OriginalDefinition.ToDisplayString();

            switch (full) {
                case "System.UInt128": return new Scalar("global::System.UInt128", "WriteUInt128", "ReadUInt128", 16);
                case "Puck.Maths.FixedQ4816": return new Fixed(1);
                case "Puck.Maths.FixedVector3": return new Fixed(3);
                case "Puck.Maths.FixedQuaternion": return new Fixed(4);
                case "System.Numerics.Vector3": return new Presentation("WriteVector", "ReadFiniteVector", 12);
                case "System.Numerics.Quaternion": return new Presentation("WriteQuaternion", "ReadFiniteQuaternion", 16);
            }

            if (AssemblyLeaves().TryGetValue(type.OriginalDefinition, out var assemblyLeaf)) {
                return MakeLeaf(assemblyLeaf, type, member, owner, codecIndex: 1);
            }
            if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } underlyingType } enumType) {
                if (ResolveUnchecked(underlyingType, null, owner) is not Scalar scalar) {
                    Report(NoForm, member?.Symbol ?? owner, member?.Name ?? owner.Name, owner.Name, type.ToDisplayString());
                    return null;
                }
                return new EnumForm(Name(type), scalar, EnumPredicate(enumType, scalar));
            }
            if (IsRecordType(type)) {
                var (min, fixedBytes) = NestedBytes((INamedTypeSymbol)type);

                return new Nested(Name(type), min, fixedBytes);
            }
            if ((type is INamedTypeSymbol named) && (named.IsTupleType || IsShape(named))) {
                var shape = ResolveShape(named);

                if (shape is null) { return null; }
                foreach (var nestedMember in shape.Members.Where(static nestedMember => (nestedMember.Kind == MemberKind.Sent) && (nestedMember.Form == Form.None))) {
                    Report(NoForm, member?.Symbol ?? owner, (member?.Name ?? owner.Name) + "." + nestedMember.Name, owner.Name, nestedMember.Type.ToDisplayString());
                }
                return new Inline(shape);
            }
            if ((type is INamedTypeSymbol inlineArray) && (inlineArray.GetAttributes().FirstOrDefault(static attribute => attribute.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.InlineArrayAttribute") is { } inlineAttribute)) {
                var element = inlineArray.GetMembers().OfType<IFieldSymbol>().First(static field => !field.IsStatic).Type;
                var equatable = inlineArray.AllInterfaces.Any(candidate => (candidate.OriginalDefinition.ToDisplayString() == "System.IEquatable<T>") && SymbolEqualityComparer.Default.Equals(candidate.TypeArguments[0], inlineArray));
                var elementForm = ResolveUnchecked(element, null, owner);

                if (!equatable || (elementForm is null)) {
                    Report(NoForm, member?.Symbol ?? owner, member?.Name ?? owner.Name, owner.Name, type.ToDisplayString());
                    return null;
                }
                return new InlineArray(elementForm, Name(type), Name(element), (int)inlineAttribute.ConstructorArguments[0].Value!);
            }
            if (CollectionOf(type) is { } collection) {
                var cap = (member is null) ? null : Attribute(member, "WireCapAttribute");
                var count = (member is null) ? null : Attribute(member, "WireCountAttribute");

                if ((cap is null) && (count is null)) {
                    Report(NoCap, member?.Symbol ?? owner, member?.Name ?? owner.Name, owner.Name);
                    return null;
                }

                var elementForm = ResolveUnchecked(collection.Element, null, owner);

                if (elementForm is null) {
                    Report(NoForm, member?.Symbol ?? owner, member?.Name ?? owner.Name, owner.Name, collection.Element.ToDisplayString());
                    return null;
                }
                return new Collection(collection.Kind, elementForm, Name(collection.Element), (int?)cap?.ConstructorArguments[0].Value ?? 0, (int?)count?.ConstructorArguments[0].Value ?? -1);
            }

            Report(NoForm, member?.Symbol ?? owner, member?.Name ?? owner.Name, owner.Name, type.ToDisplayString());
            return null;
        }

        private static (CollectionKind Kind, ITypeSymbol Element)? CollectionOf(ITypeSymbol type) {
            if (type is IArrayTypeSymbol { Rank: 1 } array) { return (CollectionKind.Array, array.ElementType); }
            if (type is not INamedTypeSymbol { TypeArguments.Length: 1 } named) { return null; }
            return named.OriginalDefinition.ToDisplayString() switch {
                "System.ReadOnlyMemory<T>" => (CollectionKind.Memory, named.TypeArguments[0]),
                "System.Collections.Immutable.ImmutableArray<T>" => (CollectionKind.Immutable, named.TypeArguments[0]),
                "System.Collections.Generic.IReadOnlyList<T>" => (CollectionKind.List, named.TypeArguments[0]),
                _ => null,
            };
        }

        private static string EnumPredicate(INamedTypeSymbol type, Scalar underlying) {
            var values = type.GetMembers().OfType<IFieldSymbol>().Where(static field => field.HasConstantValue)
                .Select(field => Convert.ToDecimal(field.ConstantValue, CultureInfo.InvariantCulture)).Distinct().OrderBy(static value => value).ToList();
            var flags = type.GetAttributes().Any(static attribute => attribute.AttributeClass?.ToDisplayString() == "System.FlagsAttribute");
            string Literal(decimal value) => value.ToString(CultureInfo.InvariantCulture);

            if (values.Count == 0) { return "false"; }
            if (flags && (values[0] >= 0)) {
                var all = values.Aggregate(0UL, static (mask, value) => mask | (ulong)value);

                return $"(({{0}} & unchecked(({underlying.Type})~0x{all.ToString("X", CultureInfo.InvariantCulture)}UL)) == 0)";
            }
            if ((values[values.Count - 1] - values[0]) == (values.Count - 1)) {
                return ((values[0] == 0) && (underlying.Type is "byte" or "ushort" or "uint" or "ulong"))
                    ? $"({{0}} <= {Literal(values[values.Count - 1])})"
                    : $"(({{0}} >= {Literal(values[0])}) && ({{0}} <= {Literal(values[values.Count - 1])}))";
            }
            return "(" + string.Join(" || ", values.Select(value => "({0} == " + Literal(value) + ")")) + ")";
        }

        private Leaf? MakeLeaf(AttributeData attribute, ITypeSymbol type, Member? member, INamedTypeSymbol owner, int codecIndex) {
            var codec = attribute.ConstructorArguments[codecIndex].Value as INamedTypeSymbol;
            var write = attribute.ConstructorArguments[codecIndex + 1].Value as string;
            var read = attribute.ConstructorArguments[codecIndex + 2].Value as string;
            var readCodec = attribute.NamedArguments.FirstOrDefault(static argument => argument.Key == "ReadCodec").Value.Value as INamedTypeSymbol ?? codec;
            var writer = codec?.GetMembers(write ?? string.Empty).OfType<IMethodSymbol>().FirstOrDefault(static method => method.IsStatic && (method.Parameters.Length == 2) && (method.Parameters[0].Type.Name == "WireWriter"));
            var reader = readCodec?.GetMembers(read ?? string.Empty).OfType<IMethodSymbol>().FirstOrDefault(static method => method.IsStatic && (method.Parameters.Length >= 1) && (method.Parameters[0].Type.Name == "WireReader") && (method.Parameters[0].RefKind == RefKind.Ref));

            if ((writer is null) || (reader is null)) {
                Report(BadDeclaration, member?.Symbol ?? owner, member?.Name ?? owner.Name, owner.Name, $"the leaf codec '{codec?.Name}.{write}' / '{readCodec?.Name}.{read}' is not a static writer and reader");
                return null;
            }

            var takesField = (reader.Parameters.Length >= 2) && (reader.Parameters[1].Name == "field") && (reader.Parameters[1].Type.SpecialType == SpecialType.System_String);

            return new Leaf(Name(codec!) + "." + write, Name(readCodec!) + "." + read, takesField, Name(type));
        }
        private static bool LeafHandlesNull(AttributeData attribute, ITypeSymbol underlying) {
            var codec = (INamedTypeSymbol)attribute.ConstructorArguments[1].Value!;
            var writer = codec.GetMembers((string)attribute.ConstructorArguments[2].Value!).OfType<IMethodSymbol>().First(static method => method.IsStatic && (method.Parameters.Length == 2));
            var parameter = writer.Parameters[1].Type;

            return underlying.IsReferenceType
                ? (parameter.NullableAnnotation == NullableAnnotation.Annotated)
                : (parameter.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T);
        }

        // The bytes a nested record takes, read from its own declaration without reporting: its own generation reports.
        private (int Min, int Fixed) NestedBytes(INamedTypeSymbol type) {
            // A record met again while its own bytes are being read (a cycle) takes no bytes for certain.
            if (m_nested.TryGetValue(type, out var known)) {
                return known is { } form ? (form.MinBytes, form.FixedBytes) : (0, -1);
            }
            m_nested[type] = null;
            if (UnionCases(type).Count > 0) {
                m_nested[type] = new Nested(Name(type), 1, -1);
                return (1, -1);
            }

            var shape = new Builder(compilation, quiet: true, nested: m_nested).ResolveShape(type);
            var sent = (shape is null) ? [] : shape.Sent.ToList();
            var result = new Nested(Name(type), MembersMin(sent), MembersFixed(sent));

            m_nested[type] = result;
            return (result.MinBytes, result.FixedBytes);
        }

        private static List<INamedTypeSymbol> UnionCases(INamedTypeSymbol type) => type.IsAbstract
            ? [.. type.GetTypeMembers().Where(nested => SymbolEqualityComparer.Default.Equals(nested.BaseType, type))]
            : [];

        // ---- emission ----

        public string Emit(INamedTypeSymbol type) {
            var code = new Code();
            var chain = new List<INamedTypeSymbol>();

            for (var current = type; current is not null; current = current.ContainingType) { chain.Insert(0, current); }
            code.Line("// <auto-generated/>");
            code.Line("#nullable enable");
            if (!type.ContainingNamespace.IsGlobalNamespace) {
                code.Line("namespace " + type.ContainingNamespace.ToDisplayString() + ";");
            }
            code.Line(string.Empty);
            foreach (var declaring in chain) {
                code.Open(Keyword(declaring) + " " + declaring.Name);
            }

            var self = Name(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated));
            var hides = (type.BaseType is { } baseType) && IsRecordType(baseType);
            var cases = UnionCases(type);

            if (cases.Count > 0) {
                EmitUnion(type, self, cases, code);
            } else if (ResolveShape(type) is { } shape) {
                var deltas = Attribute(type, "WireRecordAttribute")!.NamedArguments.Any(static argument => (argument.Key == "Deltas") && (argument.Value.Value is true));

                foreach (var member in shape.Members.Where(member => member.SharesMask && (shape.Members.IndexOf(member) == 0))) {
                    Report(BadDeclaration, member.Symbol, member.Name, type.Name, "the first member has no member before it to share a mask bit with");
                }
                EmitRecord(type, self, shape, hides, deltas, code);
            }
            for (var index = 0; index < chain.Count; index++) { code.Close(); }
            return code.ToString();
        }
        private static string Keyword(INamedTypeSymbol type) {
            var keyword = (type.TypeKind == TypeKind.Struct)
                ? (type.IsRecord ? "record struct" : "struct")
                : (type.IsRecord ? "record" : (type.TypeKind == TypeKind.Interface ? "interface" : "class"));

            return ((type.TypeKind == TypeKind.Struct) && type.IsReadOnly ? "readonly " : string.Empty) + (type.IsRefLikeType ? "ref " : string.Empty) + "partial " + keyword;
        }

        private void EmitUnion(INamedTypeSymbol type, string self, List<INamedTypeSymbol> cases, Code code) {
            var tags = new Dictionary<byte, INamedTypeSymbol>();
            var tagged = new List<(byte Tag, string Name)>();

            foreach (var @case in cases) {
                if (!IsRecordType(@case)) {
                    Report(BadCase, @case, @case.Name, type.Name, "is not a [WireRecord]");
                    continue;
                }
                if (Attribute(@case, "WireTagAttribute") is not { } tagAttribute) {
                    Report(BadCase, @case, @case.Name, type.Name, "has no [WireTag]");
                    continue;
                }

                var tag = (byte)tagAttribute.ConstructorArguments[0].Value!;

                if (tags.TryGetValue(tag, out var holder)) {
                    Report(BadCase, @case, @case.Name, type.Name, $"repeats tag {tag}, which '{holder.Name}' carries");
                    continue;
                }
                tags[tag] = @case;
                tagged.Add((tag, Name(@case)));
            }

            Doc(code, "Writes the union's case: its tag, then the case.", ("writer", "The writer."), ("value", "The value."));
            code.Open($"public static void Write(global::Puck.Networking.WireWriter writer, in {self} value)");
            code.Open("switch (value)");
            foreach (var (tag, name) in tagged) {
                code.Line($"case {name} w_case: writer.WriteByte({tag}); {name}.Write(writer, w_case); break;");
            }
            code.Line($"default: throw new global::System.InvalidOperationException(\"{type.Name} has no wire case for \" + value?.GetType().Name);");
            code.Close();
            code.Close();
            Doc(code, "Reads a case Write wrote, refusing an unknown tag.", ("reader", "The reader."));
            code.Open($"public static {self} Read(ref global::Puck.Networking.WireReader reader)");
            code.Line("var w_tag = reader.ReadByte();");
            code.Open("switch (w_tag)");
            foreach (var (tag, name) in tagged) {
                code.Line($"case {tag}: return {name}.Read(ref reader);");
            }
            code.Close();
            code.Line($"if (!reader.Failed) {{ reader.Fail({Refusal}.PayloadMalformed, \"{type.Name} has no case tagged \" + w_tag); }}");
            code.Line("return null!;");
            code.Close();
            Doc(code, "Returns the bytes Write writes for a value.", ("value", "The value."));
            code.Open($"public static int Size(in {self} value)");
            code.Open("return value switch");
            foreach (var (_, name) in tagged) {
                code.Line($"{name} w_case => 1 + {name}.Size(w_case),");
            }
            code.Line($"_ => throw new global::System.InvalidOperationException(\"{type.Name} has no wire case for \" + value?.GetType().Name),");
            code.Close(";");
            code.Close();
            Doc(code, "Returns whether two values are the same case with equal members.", ("left", "The first value."), ("right", "The second value."));
            code.Open($"public static bool WireEquals(in {self} left, in {self} right)");
            code.Open("return (left, right) switch");
            foreach (var (_, name) in tagged) {
                code.Line($"({name} w_left, {name} w_right) => {name}.WireEquals(w_left, w_right),");
            }
            code.Line("_ => false,");
            code.Close(";");
            code.Close();
        }

        private void EmitRecord(INamedTypeSymbol type, string self, Shape shape, bool hides, bool deltas, Code code) {
            var sent = shape.Sent.ToList();
            var @new = hides ? "new " : string.Empty;
            var block = BlockBytes(type, shape);

            // Write
            var table = ((sent.Count == 1) && (shape.Members.Count == 1) && (sent[0].Form is Collection { Exact: < 0, Kind: not CollectionKind.List } tableForm)) ? tableForm : null;

            Doc(code, "Writes the record in its wire form.", ("writer", "The writer."), ("value", "The value."));
            code.Open($"public static void Write(global::Puck.Networking.WireWriter writer, in {self} value)");
            if (block > 0) {
                code.Line($"writer.WriteRaw(new global::System.ReadOnlySpan<{self}>(in value));");
            } else if (table is not null) {
                code.Line($"WriteTable(writer, {Span(table, "value." + sent[0].Name)});");
            } else {
                WriteMembers(sent, member => "value." + member.Name, code);
            }
            code.Close();
            if (table is not null) {
                Doc(code, "Writes the record that holds the given elements: the bytes Write writes for it.", ("writer", "The writer."), ("elements", "The elements."));
                code.Open($"public static void WriteTable(global::Puck.Networking.WireWriter writer, global::System.ReadOnlySpan<{table.ElementType}> elements)");
                WriteSpan(table, "elements", sent[0].Field, code);
                code.Close();
            }

            // Read
            Doc(code, "Reads a record Write wrote. A malformed value latches the reader's refusal.", ("reader", "The reader."));
            code.Open($"public static {@new}{self} Read(ref global::Puck.Networking.WireReader reader)");
            if (block > 0) {
                code.Line($"var w_block = reader.ReadFixedBytes({block});");
                code.Line($"return w_block.IsEmpty ? default : global::System.Runtime.InteropServices.MemoryMarshal.Read<{self}>(w_block);");
            } else {
                var locals = ReadMembers(sent, code);

                code.Line("return " + Construct(shape, self, locals) + ";");
            }
            code.Close();

            // Size
            Doc(code, "Returns the bytes Write writes for a value.", ("value", "The value."));
            code.Open($"public static int Size(in {self} value)");
            if (block > 0) {
                code.Line($"return {block};");
            } else {
                code.Line("var w_size = 0;");
                SizeMembers(sent, member => "value." + member.Name, code);
                code.Line("return w_size;");
            }
            code.Close();

            // Equality
            Doc(code, "Returns whether two values have equal members, comparing collections by content.", ("left", "The first value."), ("right", "The second value."));
            code.Open($"public static bool WireEquals(in {self} left, in {self} right)");
            code.Line("return " + (sent.Count == 0 ? "true" : string.Join("\n            && ", sent.Select(member => Same(member.Form, "left." + member.Name, "right." + member.Name)))) + ";");
            code.Close();

            if (deltas) {
                EmitDeltas(shape, self, sent, code);
            }
        }

        // A record a block copy serves: a struct whose instance fields are, in order, its members, each one or more
        // 64-bit lanes, so its memory is its wire form on the little-endian hosts Puck targets.
        private static int BlockBytes(INamedTypeSymbol type, Shape shape) {
            if ((type.TypeKind != TypeKind.Struct) || shape.Members.Count == 0 || shape.Members.Any(static member => member.Kind != MemberKind.Sent)) { return -1; }
            if (type.GetAttributes().Any(static attribute => attribute.AttributeClass?.Name == "StructLayoutAttribute")) { return -1; }

            var fields = type.GetMembers().OfType<IFieldSymbol>().Where(static field => !field.IsStatic && !field.IsConst).ToList();

            if (fields.Count != shape.Members.Count) { return -1; }

            var bytes = 0;

            for (var index = 0; index < fields.Count; index++) {
                var member = shape.Members[index];
                var owner = (ISymbol?)fields[index].AssociatedSymbol ?? fields[index];

                if (!SymbolEqualityComparer.Default.Equals(owner, member.Symbol)) { return -1; }
                if (!Lanes(fields[index].Type, out var lanes)) { return -1; }
                if (!((member.Form is Fixed fixedForm && fixedForm.Lanes == lanes) || (member.Form is Scalar { Bytes: 8, Read: "ReadInt64" or "ReadUInt64" } && lanes == 1))) { return -1; }
                bytes += lanes * 8;
            }
            return bytes;
        }
        // Whether a type's memory is a run of 64-bit integer lanes in declaration order, and how many.
        private static bool Lanes(ITypeSymbol type, out int lanes) {
            lanes = 0;
            if (type.SpecialType is SpecialType.System_Int64 or SpecialType.System_UInt64) {
                lanes = 1;
                return true;
            }
            if ((type.TypeKind != TypeKind.Struct) || type.GetAttributes().Any(static attribute => attribute.AttributeClass?.Name == "StructLayoutAttribute")) { return false; }

            var fields = type.GetMembers().OfType<IFieldSymbol>().Where(static field => !field.IsStatic && !field.IsConst).ToList();

            if (fields.Count == 0) { return false; }
            foreach (var field in fields) {
                if (!Lanes(field.Type, out var inner)) { return false; }
                lanes += inner;
            }
            return true;
        }

        private static string Construct(Shape shape, string self, Dictionary<Member, string> locals) {
            if (shape.Tuple) {
                return "(" + string.Join(", ", shape.Members.Select(member => locals[member])) + ")";
            }

            string Value(Member member) => member.Kind switch {
                MemberKind.Derived => $"{self}.{member.DerivedMethod}({DerivedArguments(shape, member, locals)})",
                MemberKind.Local => "default!",
                _ => locals[member],
            };

            if (shape.Positional) {
                var arguments = shape.Members
                    .Where(static member => !((member.Kind == MemberKind.Local) && (member.Parameter?.HasExplicitDefaultValue == true)))
                    .Select(member => member.Name + ": " + Value(member));

                return $"new {self}(" + string.Join(", ", arguments) + ")";
            }

            var assignments = shape.Members.Where(static member => member.Kind != MemberKind.Local).Select(member => member.Name + " = " + Value(member));

            return $"new {self} {{ " + string.Join(", ", assignments) + " }";
        }
        private static string DerivedArguments(Shape shape, Member derived, Dictionary<Member, string> locals) {
            var owner = (INamedTypeSymbol)shape.Type;
            var method = owner.GetMembers(derived.DerivedMethod ?? string.Empty).OfType<IMethodSymbol>().FirstOrDefault(static method => method.IsStatic);

            if (method is null) { return string.Empty; }
            return string.Join(", ", method.Parameters.Select(parameter => {
                var source = shape.Members.FirstOrDefault(member => (member.Kind == MemberKind.Sent) && string.Equals(member.Name, parameter.Name, StringComparison.OrdinalIgnoreCase));

                return parameter.Name + ": " + ((source is null) ? "default!" : locals[source]);
            }));
        }

        // ---- write ----

        private void WriteMembers(List<Member> sent, Func<Member, string> access, Code code) {
            foreach (var run in Runs(sent)) {
                if (run.Bools) {
                    var bits = run.Members.Select((member, index) => $"({access(member)} ? {1 << index} : 0)");

                    code.Line("writer.WriteByte((byte)(" + string.Join(" | ", bits) + "));");
                } else {
                    Write(run.Members[0].Form, access(run.Members[0]), run.Members[0].Field, code);
                }
            }
        }
        private void Write(Form form, string value, string field, Code code) {
            switch (form) {
                case Bool:
                    code.Line($"writer.WriteBoolean({value});");
                    break;
                case Scalar scalar:
                    code.Line($"writer.{scalar.Write}({value});");
                    break;
                case Fixed { Lanes: 1 }:
                    code.Line($"writer.WriteInt64({value}.Value);");
                    break;
                case Fixed { Lanes: 3 }:
                    code.Line($"writer.WriteFixedVector({value});");
                    break;
                case Fixed:
                    code.Line($"writer.WriteFixedQuaternion({value});");
                    break;
                case Presentation presentation:
                    code.Line($"writer.{presentation.Write}({value});");
                    break;
                case EnumForm enumForm: {
                    var raw = Local("raw");

                    code.Line($"var {raw} = ({enumForm.Underlying.Type}){value};");
                    code.Line($"{Support}.RequireDeclared(\"{field}\", {string.Format(CultureInfo.InvariantCulture, enumForm.Valid, raw)});");
                    code.Line($"writer.{enumForm.Underlying.Write}({raw});");
                    break;
                }
                case StringForm stringForm:
                    code.Line($"{Support}.RequireString(\"{field}\", {value}, {stringForm.Cap});");
                    code.Line($"writer.WriteString({value});");
                    break;
                case Optional optional: {
                    var present = Local("present");

                    code.Open($"if ({value} is {{ }} {present})");
                    code.Line("writer.WriteBoolean(true);");
                    Write(optional.Inner, present, field, code);
                    code.Close();
                    code.Line("else { writer.WriteBoolean(false); }");
                    break;
                }
                case Nested nested:
                    code.Line($"{nested.Type}.Write(writer, {value});");
                    break;
                case Inline inline: {
                    var local = Local("shape");

                    code.Open(string.Empty);
                    code.Line($"var {local} = {value};");
                    WriteMembers(inline.Shape.Sent.ToList(), member => local + "." + (inline.Shape.Tuple ? ((IFieldSymbol)member.Symbol).Name : member.Name), code);
                    code.Close();
                    break;
                }
                case Collection { Kind: CollectionKind.List } list: {
                    var items = Local("list");
                    var index = Local("index");

                    code.Open(string.Empty);
                    code.Line($"var {items} = (global::System.Collections.Generic.IReadOnlyList<{list.ElementType}>?){value};");
                    var count = Local("count");

                    code.Line($"var {count} = {items}?.Count ?? 0;");
                    if (list.Exact >= 0) {
                        code.Line($"{Support}.RequireCount(\"{field}\", {count}, {list.Exact});");
                    } else {
                        code.Line($"{Support}.RequireCount(\"{field}\", {count}, {list.Cap});");
                        code.Line($"writer.WriteArrayCount({count});");
                    }
                    if (list.Element is Bool) {
                        code.Line($"throw new global::System.NotSupportedException(\"{field}: a list of booleans has no packed form; use an array\");");
                    } else {
                        code.Open($"for (var {index} = 0; {index} < {count}; {index}++)");
                        Write(list.Element, $"{items}![{index}]", field, code);
                        code.Close();
                        if (list.Exact >= 0) {
                            code.Open($"for (var {index}p = {count}; {index}p < {list.Exact}; {index}p++)");
                            Write(list.Element, $"default({list.ElementType})!", field, code);
                            code.Close();
                        }
                    }
                    code.Close();
                    break;
                }
                case Collection collection:
                    code.Open(string.Empty);
                    WriteSpan(collection, Span(collection, value), field, code);
                    code.Close();
                    break;
                case InlineArray inlineArray: {
                    var copy = Local("array");
                    var span = Local("span");

                    code.Open(string.Empty);
                    code.Line($"var {copy} = {value};");
                    code.Line($"global::System.ReadOnlySpan<{inlineArray.ElementType}> {span} = {copy};");
                    WriteElements(inlineArray.Element, inlineArray.ElementType, span, inlineArray.Count, field, code);
                    code.Close();
                    break;
                }
                case Leaf leaf:
                    code.Line($"{leaf.Write}(writer, {value});");
                    break;
                case Checked @checked:
                    code.Line($"{Support}.RequireAdmitted(\"{field}\", {@checked.Predicate}({value}));");
                    Write(@checked.Inner, value, field, code);
                    break;
            }
        }
        private static string Span(Collection collection, string value) => collection.Kind switch {
            CollectionKind.Memory => $"{value}.Span",
            CollectionKind.Immutable => $"({value}.IsDefault ? default(global::System.ReadOnlySpan<{collection.ElementType}>) : {value}.AsSpan())",
            _ => $"new global::System.ReadOnlySpan<{collection.ElementType}>({value})",
        };
        private void WriteSpan(Collection collection, string span, string field, Code code) {
            var elements = Local("elements");

            code.Line($"global::System.ReadOnlySpan<{collection.ElementType}> {elements} = {span};");
            if (collection.Exact >= 0) {
                code.Line($"{Support}.RequireCount(\"{field}\", {elements}.Length, {collection.Exact});");
                WriteElements(collection.Element, collection.ElementType, elements, collection.Exact, field, code);
            } else {
                code.Line($"{Support}.RequireCount(\"{field}\", {elements}.Length, {collection.Cap});");
                code.Line($"writer.WriteArrayCount({elements}.Length);");
                WriteElements(collection.Element, collection.ElementType, elements, -1, field, code);
            }
        }
        // Writes a span's elements; with an exact count, the elements present then defaults up to it. Booleans pack
        // eight to a byte.
        private void WriteElements(Form element, string elementType, string span, int exact, string field, Code code) {
            var index = Local("index");
            var total = (exact >= 0) ? exact.ToString(CultureInfo.InvariantCulture) : $"{span}.Length";

            if (element is Bool) {
                var packed = Local("packed");

                code.Open($"for (var {index} = 0; {index} < {total}; {index} += 8)");
                code.Line($"var {packed} = 0;");
                code.Line($"for (var {index}b = 0; ({index}b < 8) && (({index} + {index}b) < {span}.Length); {index}b++) {{ if ({span}[{index} + {index}b]) {{ {packed} |= 1 << {index}b; }} }}");
                code.Line($"writer.WriteByte((byte){packed});");
                code.Close();
                return;
            }
            code.Open($"for (var {index} = 0; {index} < {total}; {index}++)");
            Write(element, (exact >= 0) ? $"(({index} < {span}.Length) ? {span}[{index}] : default({elementType})!)" : $"{span}[{index}]", field, code);
            code.Close();
        }

        // ---- read ----

        private Dictionary<Member, string> ReadMembers(List<Member> sent, Code code) {
            var locals = new Dictionary<Member, string>();

            foreach (var run in Runs(sent)) {
                if (run.Bools) {
                    var bits = Local("bits");

                    code.Line($"var {bits} = reader.ReadBits(\"{run.Members[0].Field}\", {run.Members.Count});");
                    for (var index = 0; index < run.Members.Count; index++) {
                        var local = Local("flag");

                        code.Line($"var {local} = ({bits} & {1 << index}) != 0;");
                        locals[run.Members[index]] = local;
                    }
                } else {
                    locals[run.Members[0]] = Read(run.Members[0].Form, run.Members[0].Field, code);
                }
            }
            return locals;
        }
        // Emits the statements that read one value and returns the expression that holds it.
        private string Read(Form form, string field, Code code) {
            var local = Local("value");

            switch (form) {
                case Bool:
                    code.Line($"var {local} = reader.ReadBoolean();");
                    break;
                case Scalar scalar:
                    code.Line($"var {local} = reader.{scalar.Read}();");
                    break;
                case Fixed { Lanes: 1 }:
                    code.Line($"var {local} = reader.ReadFixed();");
                    break;
                case Fixed { Lanes: 3 }:
                    code.Line($"var {local} = reader.ReadFixedVector();");
                    break;
                case Fixed:
                    code.Line($"var {local} = reader.ReadFixedQuaternion();");
                    break;
                case Presentation presentation:
                    code.Line($"var {local} = reader.{presentation.Read}(\"{field}\");");
                    break;
                case EnumForm enumForm: {
                    var raw = Local("raw");

                    code.Line($"var {raw} = reader.{enumForm.Underlying.Read}();");
                    code.Line($"if (!reader.Failed && !{string.Format(CultureInfo.InvariantCulture, enumForm.Valid, raw)}) {{ reader.Fail({Refusal}.EnumValueUnknown, \"{field} wire value \" + {raw} + \" is not declared\"); }}");
                    code.Line($"var {local} = ({enumForm.Type}){raw};");
                    break;
                }
                case StringForm stringForm:
                    code.Line($"var {local} = reader.ReadString(\"{field}\", {stringForm.Cap});");
                    break;
                case Optional optional:
                    code.Line($"{optional.Type} {local} = default;");
                    code.Open("if (reader.ReadBoolean())");
                    code.Line($"{local} = {Read(optional.Inner, field, code)};");
                    code.Close();
                    break;
                case Nested nested:
                    code.Line($"var {local} = {nested.Type}.Read(ref reader);");
                    break;
                case Inline inline: {
                    var locals = ReadMembers(inline.Shape.Sent.ToList(), code);

                    code.Line($"var {local} = {Construct(inline.Shape, Name(inline.Shape.Type), locals)};");
                    break;
                }
                case Collection collection: {
                    var items = Local("items");
                    var count = (collection.Exact >= 0) ? collection.Exact.ToString(CultureInfo.InvariantCulture) : Local("count");

                    if (collection.Exact < 0) {
                        var minimum = (collection.Element is Bool) ? 0 : collection.Element.MinBytes;

                        code.Line($"var {count} = reader.ReadFittingCount(\"{field}\", {collection.Cap}, {minimum});");
                    }
                    code.Line($"var {items} = ({count} == 0) ? global::System.Array.Empty<{collection.ElementType}>() : new {collection.ElementType}[{count}];");
                    ReadElements(collection.Element, items, field, code);
                    code.Line(collection.Kind switch {
                        CollectionKind.Immutable => $"var {local} = global::System.Collections.Immutable.ImmutableArray.Create({items});",
                        CollectionKind.Memory => $"var {local} = new global::System.ReadOnlyMemory<{collection.ElementType}>({items});",
                        _ => $"var {local} = {items};",
                    });
                    break;
                }
                case InlineArray inlineArray: {
                    var span = Local("span");

                    code.Line($"var {local} = default({inlineArray.Type});");
                    code.Open(string.Empty);
                    code.Line($"global::System.Span<{inlineArray.ElementType}> {span} = {local};");
                    ReadElements(inlineArray.Element, span, field, code);
                    code.Close();
                    break;
                }
                case Leaf leaf:
                    code.Line($"var {local} = {leaf.Read}(ref reader{(leaf.ReadTakesField ? $", \"{field}\"" : string.Empty)});");
                    break;
                case Checked @checked: {
                    var inner = Read(@checked.Inner, field, code);

                    code.Line($"if (!reader.Failed && !{@checked.Predicate}({inner})) {{ reader.Fail({Refusal}.PayloadMalformed, \"{field} is outside the values its wire check admits\"); }}");
                    return inner;
                }
            }
            return local;
        }
        private void ReadElements(Form element, string span, string field, Code code) {
            var index = Local("index");

            if (element is Bool) {
                var bits = Local("bits");

                code.Open($"for (var {index} = 0; ({index} < {span}.Length) && !reader.Failed; {index} += 8)");
                code.Line($"var {bits} = reader.ReadBits(\"{field}\", global::System.Math.Min(8, {span}.Length - {index}));");
                code.Line($"for (var {index}b = 0; ({index}b < 8) && (({index} + {index}b) < {span}.Length); {index}b++) {{ {span}[{index} + {index}b] = ({bits} & (1 << {index}b)) != 0; }}");
                code.Close();
                return;
            }
            code.Open($"for (var {index} = 0; ({index} < {span}.Length) && !reader.Failed; {index}++)");
            code.Line($"{span}[{index}] = {Read(element, field, code)};");
            code.Close();
        }

        // ---- size ----

        private void SizeMembers(List<Member> sent, Func<Member, string> access, Code code) {
            var constant = 0;

            foreach (var run in Runs(sent)) {
                if (run.Bools) {
                    constant += 1;
                } else if (run.Members[0].Form.FixedBytes >= 0) {
                    constant += run.Members[0].Form.FixedBytes;
                } else {
                    Size(run.Members[0].Form, access(run.Members[0]), code);
                }
            }
            if (constant != 0) {
                code.Line($"w_size += {constant};");
            }
        }
        private void Size(Form form, string value, Code code) {
            if (form.FixedBytes >= 0) {
                code.Line($"w_size += {form.FixedBytes};");
                return;
            }
            switch (form) {
                case StringForm:
                    code.Line($"w_size += {Support}.StringSize({value});");
                    break;
                case Optional optional: {
                    var present = Local("present");

                    code.Line("w_size += 1;");
                    code.Open($"if ({value} is {{ }} {present})");
                    Size(optional.Inner, present, code);
                    code.Close();
                    break;
                }
                case Nested nested:
                    code.Line($"w_size += {nested.Type}.Size({value});");
                    break;
                case Inline inline: {
                    var local = Local("shape");

                    code.Open(string.Empty);
                    code.Line($"var {local} = {value};");
                    SizeMembers(inline.Shape.Sent.ToList(), member => local + "." + (inline.Shape.Tuple ? ((IFieldSymbol)member.Symbol).Name : member.Name), code);
                    code.Close();
                    break;
                }
                case Collection collection: {
                    var index = Local("index");

                    code.Open(string.Empty);
                    if (collection.Exact < 0) {
                        code.Line("w_size += 4;");
                    }
                    if (collection.Kind == CollectionKind.List) {
                        var items = Local("list");
                        var total = (collection.Exact >= 0) ? collection.Exact.ToString(CultureInfo.InvariantCulture) : $"({items}?.Count ?? 0)";

                        code.Line($"var {items} = (global::System.Collections.Generic.IReadOnlyList<{collection.ElementType}>?){value};");
                        if (collection.Element.FixedBytes >= 0) {
                            code.Line($"w_size += {total} * {collection.Element.FixedBytes};");
                        } else {
                            code.Open($"for (var {index} = 0; {index} < ({items}?.Count ?? 0); {index}++)");
                            Size(collection.Element, $"{items}![{index}]", code);
                            code.Close();
                            if (collection.Exact >= 0) {
                                code.Open($"for (var {index}p = ({items}?.Count ?? 0); {index}p < {collection.Exact}; {index}p++)");
                                Size(collection.Element, $"default({collection.ElementType})!", code);
                                code.Close();
                            }
                        }
                    } else {
                        var elements = Local("elements");

                        code.Line($"global::System.ReadOnlySpan<{collection.ElementType}> {elements} = {Span(collection, value)};");
                        SizeElements(collection.Element, collection.ElementType, elements, collection.Exact, code);
                    }
                    code.Close();
                    break;
                }
                case InlineArray inlineArray: {
                    var copy = Local("array");
                    var span = Local("span");

                    code.Open(string.Empty);
                    code.Line($"var {copy} = {value};");
                    code.Line($"global::System.ReadOnlySpan<{inlineArray.ElementType}> {span} = {copy};");
                    SizeElements(inlineArray.Element, inlineArray.ElementType, span, inlineArray.Count, code);
                    code.Close();
                    break;
                }
                case Leaf leaf:
                    code.Line($"w_size += {Support}.Measure({value}, static (w_writer, w_leaf) => {leaf.Write}(w_writer, w_leaf));");
                    break;
                case Checked @checked:
                    Size(@checked.Inner, value, code);
                    break;
            }
        }
        private void SizeElements(Form element, string elementType, string span, int exact, Code code) {
            var total = (exact >= 0) ? exact.ToString(CultureInfo.InvariantCulture) : $"{span}.Length";

            if (element is Bool) {
                code.Line($"w_size += ({total} + 7) / 8;");
                return;
            }
            if (element.FixedBytes >= 0) {
                code.Line($"w_size += {total} * {element.FixedBytes};");
                return;
            }

            var index = Local("index");

            code.Open($"for (var {index} = 0; {index} < {total}; {index}++)");
            Size(element, (exact >= 0) ? $"(({index} < {span}.Length) ? {span}[{index}] : default({elementType})!)" : $"{span}[{index}]", code);
            code.Close();
        }

        // ---- equality ----

        private static string Same(Form form, string left, string right) => form switch {
            Nested nested => $"{nested.Type}.WireEquals({left}, {right})",
            Inline inline => "(" + string.Join(" && ", inline.Shape.Sent.Select(member => {
                var name = inline.Shape.Tuple ? ((IFieldSymbol)member.Symbol).Name : member.Name;

                return Same(member.Form, left + "." + name, right + "." + name);
            }).DefaultIfEmpty("true")) + ")",
            Collection { Kind: CollectionKind.List } list => $"{Support}.Same<{list.ElementType}>({left}, {right})",
            Collection collection => $"{Support}.Same<{collection.ElementType}>({Span(collection, left)}, {Span(collection, right)})",
            Checked @checked => Same(@checked.Inner, left, right),
            _ => $"global::System.Collections.Generic.EqualityComparer<{TypeOf(form)}>.Default.Equals({left}, {right})",
        };
        private static string TypeOf(Form form) => form switch {
            Bool => "bool",
            Scalar scalar => scalar.Type,
            Fixed { Lanes: 1 } => "global::Puck.Maths.FixedQ4816",
            Fixed { Lanes: 3 } => "global::Puck.Maths.FixedVector3",
            Fixed => "global::Puck.Maths.FixedQuaternion",
            Presentation { MinBytes: 12 } => "global::System.Numerics.Vector3",
            Presentation => "global::System.Numerics.Quaternion",
            EnumForm enumForm => enumForm.Type,
            StringForm => "string",
            Optional optional => optional.Type,
            InlineArray inlineArray => inlineArray.Type,
            Leaf leaf => leaf.Type,
            _ => "object",
        };

        // ---- deltas ----

        private void EmitDeltas(Shape shape, string self, List<Member> sent, Code code) {
            var groups = new List<List<Member>>();

            foreach (var member in sent) {
                if (member.SharesMask && (groups.Count > 0)) {
                    groups[groups.Count - 1].Add(member);
                } else {
                    groups.Add([member]);
                }
            }

            var maskBytes = (groups.Count + 7) / 8;

            Doc(code, "Writes the difference of a value from a baseline: a mask of the members that changed, then each changed member in its delta form. ReadDelta against the same baseline gives the value back exactly.", ("writer", "The writer."), ("baseline", "The value the reader holds."), ("value", "The value."));
            code.Open($"public static void WriteDelta(global::Puck.Networking.WireWriter writer, in {self} baseline, in {self} value)");
            if (groups.Count > 0) {
                code.Line($"global::System.Span<byte> w_mask = stackalloc byte[{maskBytes}];");
                code.Line("w_mask.Clear();");
                for (var group = 0; group < groups.Count; group++) {
                    var changed = string.Join(" || ", groups[group].Select(member => "!" + Same(member.Form, "baseline." + member.Name, "value." + member.Name)));

                    code.Line($"if ({changed}) {{ w_mask[{group / 8}] |= {1 << (group % 8)}; }}");
                }
                code.Line("writer.WriteBytes(w_mask);");
                for (var group = 0; group < groups.Count; group++) {
                    var members = groups[group];

                    if ((members.Count == 1) && (members[0].Form is Bool)) { continue; }
                    code.Open($"if ((w_mask[{group / 8}] & {1 << (group % 8)}) != 0)");
                    foreach (var member in members) {
                        WriteDeltaMember(member, code);
                    }
                    code.Close();
                }
            }
            code.Close();

            Doc(code, "Reads a difference WriteDelta wrote against the same baseline, refusing a mask bit no member owns.", ("reader", "The reader."), ("baseline", "The value the writer differenced against."));
            code.Open($"public static {self} ReadDelta(ref global::Puck.Networking.WireReader reader, in {self} baseline)");

            var locals = new Dictionary<Member, string>();

            for (var maskByte = 0; maskByte < maskBytes; maskByte++) {
                code.Line($"var w_mask{maskByte} = reader.ReadBits(\"{shape.Type.Name} delta mask\", {Math.Min(8, groups.Count - (maskByte * 8))});");
            }
            for (var group = 0; group < groups.Count; group++) {
                var bit = $"(w_mask{group / 8} & {1 << (group % 8)}) != 0";
                var members = groups[group];

                if ((members.Count == 1) && (members[0].Form is Bool)) {
                    var local = Local("flag");

                    code.Line($"var {local} = ({bit}) ? !baseline.{members[0].Name} : baseline.{members[0].Name};");
                    locals[members[0]] = local;
                    continue;
                }
                foreach (var member in members) {
                    var local = Local("member");

                    code.Line($"var {local} = baseline.{member.Name};");
                    locals[member] = local;
                }
                code.Open($"if ({bit})");
                foreach (var member in members) {
                    code.Line($"{locals[member]} = {ReadDeltaMember(member, code)};");
                }
                code.Close();
            }
            code.Line("return " + Construct(shape, self, locals) + ";");
            code.Close();
        }
        private void WriteDeltaMember(Member member, Code code) {
            var form = (member.Form is Checked @checked) ? @checked.Inner : member.Form;

            if (member.Delta == DeltaForm.Difference) {
                foreach (var lane in DeltaLanes(form)) {
                    code.Line($"writer.WriteZigZag(unchecked((long)value.{member.Name}{lane} - (long)baseline.{member.Name}{lane}));");
                }
                return;
            }
            Write(member.Form, "value." + member.Name, member.Field, code);
        }
        private string ReadDeltaMember(Member member, Code code) {
            var form = (member.Form is Checked @checked) ? @checked.Inner : member.Form;

            if (member.Delta != DeltaForm.Difference) {
                return Read(member.Form, member.Field, code);
            }

            string Lane(string lane) => $"unchecked((long)baseline.{member.Name}{lane} + reader.ReadZigZag())";
            string Scalar(string lane) => $"new global::Puck.Maths.FixedQ4816({Lane(lane)})";

            var local = Local("delta");
            var value = form switch {
                Fixed { Lanes: 1 } => Scalar(".Value"),
                Fixed { Lanes: 3 } => $"new global::Puck.Maths.FixedVector3({Scalar(".X.Value")}, {Scalar(".Y.Value")}, {Scalar(".Z.Value")})",
                Fixed => $"new global::Puck.Maths.FixedQuaternion({Scalar(".X.Value")}, {Scalar(".Y.Value")}, {Scalar(".Z.Value")}, {Scalar(".W.Value")})",
                Scalar scalar => $"unchecked(({scalar.Type}){Lane(string.Empty)})",
                _ => "default",
            };

            code.Line($"var {local} = {value};");
            if (member.Form is Checked check) {
                code.Line($"if (!reader.Failed && !{check.Predicate}({local})) {{ reader.Fail({Refusal}.PayloadMalformed, \"{member.Field} is outside the values its wire check admits\"); }}");
            }
            return local;
        }
        private static IEnumerable<string> DeltaLanes(Form form) => form switch {
            Fixed { Lanes: 1 } => [".Value"],
            Fixed { Lanes: 3 } => [".X.Value", ".Y.Value", ".Z.Value"],
            Fixed => [".X.Value", ".Y.Value", ".Z.Value", ".W.Value"],
            _ => [string.Empty],
        };

        private static void Doc(Code code, string summary, params (string Name, string Text)[] parameters) {
            code.Line($"/// <summary>{summary}</summary>");
            foreach (var (name, text) in parameters) {
                code.Line($"/// <param name=\"{name}\">{text}</param>");
            }
        }
    }

    private sealed class Code {
        private readonly StringBuilder m_text = new();
        private int m_depth;

        public void Line(string line) {
            if (line.Length != 0) { m_text.Append(' ', m_depth * 4); }
            m_text.Append(line).Append('\n');
        }
        public void Open(string header) {
            if (header.Length != 0) { Line(header + " {"); } else { Line("{"); }
            m_depth++;
        }
        public void Close(string tail = "") {
            m_depth--;
            Line("}" + tail);
        }
        public override string ToString() => m_text.ToString();
    }
}
