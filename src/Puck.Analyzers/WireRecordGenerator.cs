using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Puck.Analyzers;

/// <summary>Writes the wire codec of every <c>[WireRecord]</c> type from the type's own declaration, so a record's
/// writer, reader, exact sizer, content comparison, digests, text form, presentation codec, delta codec and section walk
/// cannot disagree about a member: each is produced from the one member list. Members are written in declaration
/// order; booleans that stand together share bytes; every enum is validated on read; every string and collection
/// carries a cap the writer and the reader both enforce; a record of only 64-bit lanes is copied as one block.</summary>
/// <remarks>The model handed between pipeline steps is the generated text and its diagnostics, both value-equal, so an
/// edit that leaves a record's text unchanged does not rerun the output step. What refuses to build: a member with no
/// form (<c>WIRE001</c>), a string or collection with no cap (<c>WIRE002</c>), a union case with no tag or a repeated
/// tag (<c>WIRE003</c>), a record that is not partial or is generic (<c>WIRE004</c>), a declaration the generator
/// cannot resolve (<c>WIRE005</c>), and a member that is not classified sent, local or derived, or is classified twice
/// (<c>WIRE006</c>).</remarks>
[Generator(LanguageNames.CSharp)]
public sealed class WireRecordGenerator : IIncrementalGenerator {
    private const string Namespace = "Puck.Networking";
    private const string RecordAttribute = Namespace + ".WireRecordAttribute";
    private const string Category = "Puck.Wire";
    private const string Support = "global::Puck.Networking.WireRecordSupport";
    private const string Refusal = "global::Puck.Networking.WireRefusal";
    private const string Invariant = "global::System.Globalization.CultureInfo.InvariantCulture";

    private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>WIRE001: a sent member has no wire form.</summary>
    public static readonly DiagnosticDescriptor NoForm = new(
        id: "WIRE001",
        title: "A sent wire record member must have a wire form",
        messageFormat: "'{0}' of wire record '{1}' has type '{2}', which has no wire form: make it a [WireRecord], declare its [WireLeaf] or [WireShape], or classify the member [WireLocal] or [WireDerived]",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    /// <summary>WIRE002: a string or collection member has no cap.</summary>
    public static readonly DiagnosticDescriptor NoCap = new(
        id: "WIRE002",
        title: "A wire string or collection must have a cap",
        messageFormat: "'{0}' of wire record '{1}' is a string or collection with no cap: declare [WireSent(Cap = …)] or [WireSent(Count = …)]",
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
    /// <summary>WIRE006: a member is not classified, or is classified more than once.</summary>
    public static readonly DiagnosticDescriptor Unclassified = new(
        id: "WIRE006",
        title: "Every wire record member must be classified once",
        messageFormat: "'{0}' of wire record '{1}' {2}: mark it exactly one of [WireSent], [WireLocal] or [WireDerived]",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    /// <summary>WIRE007: a wire attribute does not carry the constructor arguments its declaration takes.</summary>
    public static readonly DiagnosticDescriptor Malformed = new(
        id: "WIRE007",
        title: "A wire attribute must carry the arguments its declaration takes",
        messageFormat: "the [{0}] on '{1}' does not carry {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly ImmutableArray<DiagnosticDescriptor> Descriptors = [NoForm, NoCap, BadCase, NotPartial, BadDeclaration, Unclassified, Malformed];

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context) {
        var records = context.SyntaxProvider.ForAttributeWithMetadataName(
            fullyQualifiedMetadataName: RecordAttribute,
            predicate: static (node, _) => node is TypeDeclarationSyntax,
            transform: static (record, cancellationToken) => Build(record, cancellationToken)
        );
        // The assembly's leaf and shape declarations are read by every record's build, which skips a malformed one;
        // this step reports each once.
        var assembly = context.CompilationProvider.Select(static (compilation, _) => new EquatableArray<Problem>([.. AssemblyProblems(compilation)]));

        context.RegisterSourceOutput(records, static (output, generated) => {
            ReportAll(output, generated.Problems);
            if (generated.Source is { } source) {
                output.AddSource(generated.Hint, source);
            }
        });
        context.RegisterSourceOutput(assembly, static (output, problems) => ReportAll(output, problems));
    }

    private static void ReportAll(SourceProductionContext output, EquatableArray<Problem> problems) {
        foreach (var problem in problems) {
            output.ReportDiagnostic(Diagnostic.Create(
                Descriptors[problem.Rule],
                Location.Create(problem.Path, problem.Span, problem.Lines),
                problem.Arguments.ToArray<object>()
            ));
        }
    }
    private static IEnumerable<Problem> AssemblyProblems(Compilation compilation) {
        foreach (var attribute in compilation.Assembly.GetAttributes()) {
            var name = attribute.AttributeClass?.Name;
            var malformed = name switch {
                "WireLeafAttribute" when IsWireAttribute(attribute) && !IsAssemblyLeaf(attribute) => "the leaf type, codec, writer, reader, sizer and minimum size",
                "WireShapeAttribute" when IsWireAttribute(attribute) && (Argument<ITypeSymbol>(attribute, 0) is null) => "the shape's type",
                "WireShapeAttribute" when IsWireAttribute(attribute) && (attribute.NamedArguments.FirstOrDefault(static argument => argument.Key == "Check").Value.Value is string check) &&
                    !((attribute.NamedArguments.FirstOrDefault(static argument => argument.Key == "CheckHost").Value.Value is INamedTypeSymbol host) &&
                        host.GetMembers(check).OfType<IMethodSymbol>().Any(static method => method.IsStatic && (method.Parameters.Length == 2) && (method.Parameters[0].RefKind == RefKind.Ref))) =>
                    $"a CheckHost declaring a static {check}(ref WireReader, in T)",
                "WireShapeMemberAttribute" when IsWireAttribute(attribute) && !((Argument<INamedTypeSymbol>(attribute, 0) is { } owner) && (Argument<string>(attribute, 1) is { } member) && owner.GetMembers(member).Any()) =>
                    "a shape type and the name of one of its members",
                _ => null,
            };

            if ((malformed is not null) && (attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() is { SourceTree: { } tree } location)) {
                yield return new Problem(Descriptors.IndexOf(Malformed), tree.FilePath, location.SourceSpan, location.GetLineSpan().Span, new EquatableArray<string>([name!, compilation.AssemblyName ?? "the assembly", malformed]));
            }
        }
    }
    private static bool IsWireAttribute(AttributeData attribute) => attribute.AttributeClass?.ContainingNamespace?.ToDisplayString() == Namespace;
    private static bool IsAssemblyLeaf(AttributeData attribute) => (attribute.ConstructorArguments.Length == 6) && (Argument<ITypeSymbol>(attribute, 0) is not null);
    // A constructor argument of the expected kind, or null when the attribute has no such argument or it did not bind:
    // an attribute whose arguments do not match its declaration reports WIRE007, never throws.
    private static T? Argument<T>(AttributeData attribute, int index) where T : class =>
        ((index < attribute.ConstructorArguments.Length) && (attribute.ConstructorArguments[index] is { Kind: not TypedConstantKind.Error, Value: T value })) ? value : null;
    private static T? ArgumentValue<T>(AttributeData attribute, int index) where T : struct =>
        ((index < attribute.ConstructorArguments.Length) && (attribute.ConstructorArguments[index] is { Kind: not TypedConstantKind.Error, Value: T value })) ? value : null;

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

    // Keys a shape member's declaration by its shape type, compared as symbols, and its member's name.
    private sealed class ShapeMemberComparer : IEqualityComparer<(ITypeSymbol Type, string Member)> {
        public static ShapeMemberComparer Instance { get; } = new();

        public bool Equals((ITypeSymbol Type, string Member) x, (ITypeSymbol Type, string Member) y) =>
            SymbolEqualityComparer.Default.Equals(x.Type, y.Type) && string.Equals(x.Member, y.Member, StringComparison.Ordinal);
        public int GetHashCode((ITypeSymbol Type, string Member) obj) =>
            unchecked((SymbolEqualityComparer.Default.GetHashCode(obj.Type) * 31) + StringComparer.Ordinal.GetHashCode(obj.Member));
    }
    private enum CollectionKind { Array, Memory, Immutable, List, MutableList }
    // The values of Puck.Networking.WireDeltaForm.
    private enum DeltaForm { Implied, Replace, Difference, Nested, Elements }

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
        public bool Lossy { get; set; }
        public int Cap { get; set; }
        public int Count { get; set; }
        public bool Count16 { get; set; }
        // The caps of the strings and of the collections the member holds inside its elements and tuples.
        public int StringCap { get; set; }
        public int ElementCap { get; set; }
        // Whether the member's strings are sent as UTF-16 code units rather than UTF-8.
        public bool Utf16 { get; set; }
        // Whether the member stands for an element of a collection the declared member holds, so the declared member's
        // own leaf and check do not apply to it.
        public bool Element { get; set; }
        public string Field { get; set; } = string.Empty;
        // The member's name in an access expression: a tuple element's field name, else its own.
        public string Access { get; set; } = string.Empty;
    }
    private sealed class Shape(ITypeSymbol type, List<Member> members, bool positional, bool tuple) {
        public ITypeSymbol Type { get; } = type;
        public List<Member> Members { get; } = members;
        public bool Positional { get; } = positional;
        public bool Tuple { get; } = tuple;
        public bool RequireClassification { get; init; }
        // A [WireShape]'s check, as "Host.Method", called on every value read; or null.
        public string? Check { get; set; }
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
    private sealed class Presentation(string type, string write, string read, int bytes) : Form {
        public string Type { get; } = type;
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
    private sealed class StringForm(int cap, bool utf16) : Form {
        public int Cap { get; } = cap;
        public bool Utf16 { get; } = utf16;
        public override int MinBytes => Utf16 ? 4 : 2;
        public override int FixedBytes => -1;
    }
    private sealed class Optional(Form inner, string type) : Form {
        public Form Inner { get; } = inner;
        public string Type { get; } = type;
        public override int MinBytes => 1;
        public override int FixedBytes => -1;
    }
    private sealed class Nested(string type, int minBytes, int fixedBytes, bool deltas) : Form {
        public string Type { get; } = type;
        public bool Deltas { get; } = deltas;
        public override int MinBytes => minBytes;
        public override int FixedBytes => fixedBytes;
    }
    private sealed class Inline(Shape shape) : Form {
        public Shape Shape { get; } = shape;
        public override int MinBytes => MembersMin(Shape.Sent.ToList());
        public override int FixedBytes => MembersFixed(Shape.Sent.ToList());
    }
    private sealed class Collection(CollectionKind kind, Form element, string elementType, int cap, int exact, bool count16) : Form {
        public CollectionKind Kind { get; } = kind;
        public Form Element { get; } = element;
        public string ElementType { get; } = elementType;
        public int Cap { get; } = cap;
        public int Exact { get; } = exact;
        public int CountBytes => count16 ? 2 : 4;
        public string WidthArgument => count16 ? ", count16: true" : string.Empty;
        public string WriteCount(string length) => count16
            ? $"writer.WriteUInt16(checked((ushort){length}));"
            : $"writer.WriteArrayCount({length});";
        public override int MinBytes => (Exact < 0) ? CountBytes : ElementBytes(Element, Exact, min: true);
        public override int FixedBytes => ((Exact >= 0) && (Element.FixedBytes >= 0)) ? ElementBytes(Element, Exact, min: false) : -1;
    }
    // A dictionary, written as its count and then its pairs in ascending key order, so equal maps write equal bytes.
    private sealed class Map(Form key, Form value, string keyType, string valueType, int cap) : Form {
        public Form Key { get; } = key;
        public Form Value { get; } = value;
        public string KeyType { get; } = keyType;
        public string ValueType { get; } = valueType;
        public int Cap { get; } = cap;
        public string Comparer => (KeyType == "string") ? "global::System.StringComparer.Ordinal" : $"global::System.Collections.Generic.Comparer<{KeyType}>.Default";
        public override int MinBytes => 4;
        public override int FixedBytes => -1;
    }
    private sealed class InlineArray(Form element, string type, string elementType, int count) : Form {
        public Form Element { get; } = element;
        public string Type { get; } = type;
        public string ElementType { get; } = elementType;
        public int Count { get; } = count;
        public override int MinBytes => ElementBytes(Element, Count, min: true);
        public override int FixedBytes => (Element.FixedBytes >= 0) ? ElementBytes(Element, Count, min: false) : -1;
    }
    private sealed class Leaf(string write, string read, bool readTakesField, string type, string size, int minBytes) : Form {
        public string Write { get; } = write;
        public string Read { get; } = read;
        public bool ReadTakesField { get; } = readTakesField;
        public string Type { get; } = type;
        public string Size { get; } = size;
        public override int MinBytes => minBytes;
        public override int FixedBytes => -1;
    }
    private sealed class Checked(Form inner, string predicate) : Form {
        public Form Inner { get; } = inner;
        public string Predicate { get; } = predicate;
        public override int MinBytes => Inner.MinBytes;
        public override int FixedBytes => Inner.FixedBytes;
    }

    private static Form Unchecked(Form form) => (form is Checked @checked) ? @checked.Inner : form;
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
        private Dictionary<ITypeSymbol, AttributeData>? m_shapes;
        private Dictionary<(ITypeSymbol Type, string Member), AttributeData>? m_shapeMembers;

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
                m_shapeMembers = new(ShapeMemberComparer.Instance);
                foreach (var attribute in compilation.Assembly.GetAttributes()) {
                    var name = attribute.AttributeClass?.ToDisplayString();

                    if ((name == Namespace + ".WireLeafAttribute") && IsAssemblyLeaf(attribute) && (Argument<ITypeSymbol>(attribute, 0) is { } leaf)) {
                        m_leaves[leaf] = attribute;
                    } else if ((name == Namespace + ".WireShapeAttribute") && (Argument<ITypeSymbol>(attribute, 0) is { } shape)) {
                        m_shapes[shape] = attribute;
                    } else if ((name == Namespace + ".WireShapeMemberAttribute") && (Argument<ITypeSymbol>(attribute, 0) is { } owner) && (Argument<string>(attribute, 1) is { } member)) {
                        m_shapeMembers[(owner, member)] = attribute;
                    }
                }
            }
            return m_leaves;
        }
        private bool IsShape(ITypeSymbol type, out AttributeData? shape) {
            AssemblyLeaves();
            return m_shapes!.TryGetValue(type.OriginalDefinition, out shape);
        }
        private AttributeData? ShapeMember(ITypeSymbol type, string member) {
            AssemblyLeaves();
            return m_shapeMembers!.TryGetValue((type.OriginalDefinition, member), out var declared) ? declared : null;
        }

        private static object? Named(AttributeData attribute, string name) =>
            attribute.NamedArguments.FirstOrDefault(argument => argument.Key == name).Value.Value;
        private static AttributeData? Attribute(ISymbol? symbol, string name) =>
            symbol?.GetAttributes().FirstOrDefault(attribute => attribute.AttributeClass?.ToDisplayString() == Namespace + "." + name);
        private static AttributeData? Attribute(Member member, string name) => Attribute(member.Parameter, name) ?? Attribute(member.Symbol, name);
        private static bool IsRecordType(ITypeSymbol type) => Attribute(type, "WireRecordAttribute") is not null;
        private static bool IsDeltaRecord(ITypeSymbol type) => Attribute(type, "WireRecordAttribute") is { } record && Named(record, "Deltas") is true;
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

        // A tuple's elements take the caps the member holding it declares for what it holds (inherited).
        private Shape? ResolveShape(INamedTypeSymbol type, Member? holder = null) {
            if (type.IsTupleType) {
                var elements = type.TupleElements.Select(element => new Member(element.Name, element.Type, element, null)).ToList();
                var tuple = new Shape(type, elements, positional: false, tuple: true);

                foreach (var member in elements) {
                    Classify(member, type, implied: true, inherited: holder);
                    member.Access = ((IFieldSymbol)member.Symbol).Name;
                }
                return tuple;
            }

            var isShape = IsShape(type, out var shapeAttribute);
            var shapeCap = (shapeAttribute is not null) && (Named(shapeAttribute, "Cap") is int declaredCap) ? declaredCap : 0;
            var shapeHolder = isShape ? new Member(type.Name, type, type, null) { StringCap = shapeCap, ElementCap = shapeCap } : null;
            var constructor = (type.IsRecord || isShape) ? PrimaryConstructor(type) : null;
            var members = new List<Member>();

            if ((constructor is null) && isShape) {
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
                // State a positional record holds outside its constructor is a member its constructor cannot carry: it is
                // never sent, and is declared local so the definition still mentions it.
                foreach (var field in type.GetMembers().OfType<IFieldSymbol>().Where(static field => !field.IsStatic && !field.IsConst && field.Locations.Any(static location => location.IsInSource))) {
                    var owner = (ISymbol?)field.AssociatedSymbol ?? field;

                    if (!properties.Contains(owner) && (Attribute(owner, "WireLocalAttribute") is null)) {
                        Report(Unclassified, owner, owner.Name, type.Name, "is state outside the primary constructor and not [WireLocal]");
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

            var shape = new Shape(type, members, positional: constructor is not null, tuple: false) {
                RequireClassification = shapeAttribute is not null && Named(shapeAttribute, "RequireClassification") is true,
            };

            if ((shapeAttribute is not null) && (Named(shapeAttribute, "Check") is string check)) {
                if ((Named(shapeAttribute, "CheckHost") is INamedTypeSymbol host) &&
                    host.GetMembers(check).OfType<IMethodSymbol>().Any(static method => method.IsStatic && (method.Parameters.Length == 2) && (method.Parameters[0].RefKind == RefKind.Ref))) {
                    shape.Check = Name(host) + "." + check;
                } else {
                    Report(BadDeclaration, type, type.Name, type.Name, $"no static method '{check}(ref WireReader, in {type.Name})' of the shape's CheckHost checks it");
                }
            }

            foreach (var member in members) {
                Classify(member, type, implied: isShape && !shape.RequireClassification, inherited: shapeHolder, holder: holder);
                member.Access = member.Name;
            }
            return shape;
        }
        private static bool IsString(ITypeSymbol type) => type.SpecialType == SpecialType.System_String;
        private static IMethodSymbol? PrimaryConstructor(INamedTypeSymbol type) => type.InstanceConstructors
            .Where(constructor => (constructor.Parameters.Length > 0) &&
                !((constructor.Parameters.Length == 1) && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, type)) &&
                constructor.Parameters.All(parameter => type.GetMembers(parameter.Name).OfType<IPropertySymbol>().Any(property => !property.IsStatic && SymbolEqualityComparer.Default.Equals(property.Type, parameter.Type))))
            .OrderByDescending(static constructor => constructor.Parameters.Length)
            .FirstOrDefault();

        // Classifies a member from its one classification. A tuple element or a [WireShape] member, which cannot carry an
        // attribute, is sent by the classification of the member that holds it (implied), taking the caps that member
        // declares for what it holds, or for a shape's member what a [WireShapeMember] declares for it.
        private void Classify(Member member, INamedTypeSymbol owner, bool implied, Member? inherited, Member? holder = null) {
            member.Field = owner.Name + "." + member.Name;

            var sent = Attribute(member, "WireSentAttribute");
            var local = Attribute(member, "WireLocalAttribute");
            var derived = Attribute(member, "WireDerivedAttribute");
            var classifications = ((sent is null) ? 0 : 1) + ((local is null) ? 0 : 1) + ((derived is null) ? 0 : 1);

            if ((!implied && classifications == 0) || classifications > 1) {
                // A shape imported from another assembly has no source location here. Diagnose its use instead.
                var at = member.Symbol.Locations.Any(static location => location.IsInSource) ? member.Symbol : holder?.Symbol;
                Report(Unclassified, at, member.Name, owner.Name, (classifications == 0) ? "is not classified" : "is classified more than once");
            }
            if ((sent is null) && ((Attribute(member, "WireCheckAttribute") ?? Attribute(member, "WireLeafAttribute")) is not null) && (classifications != 0)) {
                Report(BadDeclaration, member.Symbol, member.Name, owner.Name, "only a [WireSent] member declares a check or a leaf");
            }
            if (local is not null) {
                member.Kind = MemberKind.Local;
                return;
            }
            if (derived is not null) {
                member.Kind = MemberKind.Derived;
                member.DerivedMethod = Argument<string>(derived, 0);
                if (member.DerivedMethod is null) {
                    Report(Malformed, member.Symbol, "WireDerived", owner.Name + "." + member.Name, "the name of the method that rebuilds it");
                } else if (owner.GetMembers(member.DerivedMethod).OfType<IMethodSymbol>().FirstOrDefault(static method => method.IsStatic) is null) {
                    Report(BadDeclaration, member.Symbol, member.Name, owner.Name, $"no static method '{member.DerivedMethod}' rebuilds it");
                }
                return;
            }
            if (sent is not null) {
                member.Cap = Named(sent, "Cap") is int cap ? cap : 0;
                member.Count = Named(sent, "Count") is int count ? count : 0;
                member.Count16 = Named(sent, "Count16") is true;
                member.SharesMask = Named(sent, "SharesMask") is true;
                member.Lossy = (Named(sent, "Presentation") is byte presentation) && (presentation != 0);
                Holds(member, sent);
            } else if (implied) {
                member.StringCap = inherited?.StringCap ?? 0;
                member.ElementCap = inherited?.ElementCap ?? 0;
                member.Utf16 = inherited?.Utf16 ?? false;
                member.Cap = IsString(member.Type) ? member.StringCap : member.ElementCap;
                if (ShapeMember(owner, member.Name) is { } shapeMember) {
                    if (Named(shapeMember, "Cap") is int shapeMemberCap) { member.Cap = shapeMemberCap; }
                    Holds(member, shapeMember);
                }
            }
            member.Form = Resolve(member.Type, member, owner) ?? Form.None;
            if (member.Count16 && Unchecked(member.Form) is not Collection { Exact: < 0, Cap: > 0 and <= ushort.MaxValue }) {
                Report(BadDeclaration, member.Symbol, member.Name, owner.Name, "Count16 needs a variable collection with a cap no greater than 65535");
            }
            member.Delta = ResolveDelta(member, owner, (sent is null) ? DeltaForm.Implied : (Named(sent, "Delta") is byte declared ? (DeltaForm)declared : DeltaForm.Implied));
            if (member.Lossy && (Unchecked(member.Form) is not Fixed)) {
                Report(BadDeclaration, member.Symbol, member.Name, owner.Name, "only a fixed-point member has a lossy presentation form");
                member.Lossy = false;
            }
        }
        // The caps and text form a declaration ([WireSent] or [WireShapeMember]) states for what the member holds.
        private static void Holds(Member member, AttributeData declaration) {
            if (Named(declaration, "StringCap") is int stringCap) { member.StringCap = stringCap; }
            if (Named(declaration, "ElementCap") is int elementCap) { member.ElementCap = elementCap; }
            if (Named(declaration, "Text") is byte text) { member.Utf16 = (text == 1); }
        }
        // The member that stands for one element of a collection the member holds: a string element takes the member's
        // string cap and any other element its element cap, and the element holds what the member holds.
        private static Member ElementOf(Member member, ITypeSymbol element) => new(member.Name, element, member.Symbol, member.Parameter) {
            Cap = IsString(element) ? member.StringCap : member.ElementCap,
            StringCap = member.StringCap,
            ElementCap = member.ElementCap,
            Utf16 = member.Utf16,
            Element = true,
            Field = member.Field,
        };
        private DeltaForm ResolveDelta(Member member, INamedTypeSymbol owner, DeltaForm declared) {
            var form = Unchecked(member.Form);
            var elements = (form is Collection { Exact: < 0, Element: Nested { Deltas: true } });

            switch (declared) {
                case DeltaForm.Implied:
                    return form switch {
                        Fixed => DeltaForm.Difference,
                        Nested { Deltas: true } => DeltaForm.Nested,
                        _ when elements => DeltaForm.Elements,
                        _ => DeltaForm.Replace,
                    };
                case DeltaForm.Difference when form is not (Fixed or Presentation or Scalar { Bytes: <= 8, Read: not "ReadDouble" }):
                    Report(BadDeclaration, member.Symbol, member.Name, owner.Name, "only a fixed-point, integer or single-precision member travels as a difference");
                    return DeltaForm.Replace;
                case DeltaForm.Nested when form is not (Nested { Deltas: true } or Inline):
                    Report(BadDeclaration, member.Symbol, member.Name, owner.Name, "only a record with deltas or an inline shape travels as its own delta");
                    return DeltaForm.Replace;
                case DeltaForm.Elements when !elements:
                    Report(BadDeclaration, member.Symbol, member.Name, owner.Name, "only a counted collection of records with deltas travels element by element");
                    return DeltaForm.Replace;
                default:
                    return declared;
            }
        }

        // ---- forms ----

        private Form? Resolve(ITypeSymbol type, Member? member, INamedTypeSymbol owner) {
            var form = ResolveUnchecked(type, member, owner);

            if ((form is not null) && (member is not null) && (Attribute(member, "WireCheckAttribute") is { } check)) {
                var host = Argument<ITypeSymbol>(check, 0);
                var method = Argument<string>(check, 1);

                if ((host is null) || (method is null)) {
                    Report(Malformed, member.Symbol, "WireCheck", owner.Name + "." + member.Name, "the predicate's type and method name");
                    return form;
                }
                if (!host.GetMembers(method).OfType<IMethodSymbol>().Any(static candidate => candidate.IsStatic && (candidate.Parameters.Length == 1))) {
                    Report(BadDeclaration, member.Symbol, member.Name, owner.Name, $"no static one-argument predicate '{method}' checks it");
                    return form;
                }
                return new Checked(form, Name(host) + "." + method);
            }
            return form;
        }
        private Form? ResolveUnchecked(ITypeSymbol type, Member? member, INamedTypeSymbol owner) {
            var memberLeaf = (member is null) ? null : Attribute(member, "WireLeafAttribute");

            // A member's leaf names the form of its value, or with Elements the form of each element it holds.
            if ((memberLeaf is not null) && ((Named(memberLeaf, "Elements") is true) == member!.Element)) {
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
                        return new Leaf(leaf.Write, leaf.Read, leaf.ReadTakesField, Name(type), leaf.Size, leaf.MinBytes);
                    }
                    return new Optional(leaf, Name(type));
                }

                var inner = ResolveUnchecked(underlying, member, owner);

                return (inner is null) ? null : new Optional(inner, Name(type));
            }

            switch (type.SpecialType) {
                case SpecialType.System_Boolean: return Bool.Instance;
                case SpecialType.System_Byte: return new Scalar("byte", "WriteByte", "ReadByte", 1);
                case SpecialType.System_SByte: return new Scalar("sbyte", "WriteSByte", "ReadSByte", 1);
                case SpecialType.System_Int16: return new Scalar("short", "WriteInt16", "ReadInt16", 2);
                case SpecialType.System_UInt16: return new Scalar("ushort", "WriteUInt16", "ReadUInt16", 2);
                case SpecialType.System_Int32: return new Scalar("int", "WriteInt32", "ReadInt32", 4);
                case SpecialType.System_UInt32: return new Scalar("uint", "WriteUInt32", "ReadUInt32", 4);
                case SpecialType.System_Int64: return new Scalar("long", "WriteInt64", "ReadInt64", 8);
                case SpecialType.System_UInt64: return new Scalar("ulong", "WriteUInt64", "ReadUInt64", 8);
                case SpecialType.System_Single: return new Scalar("float", "WriteSingle", "ReadSingle", 4);
                case SpecialType.System_Double: return new Scalar("double", "WriteDouble", "ReadDouble", 8);
                case SpecialType.System_String:
                    if (member is { Cap: > 0 }) {
                        return new StringForm(member.Cap, member.Utf16);
                    }
                    Report(NoCap, member?.Symbol ?? owner, member?.Name ?? owner.Name, owner.Name);
                    return null;
            }

            var full = type.OriginalDefinition.ToDisplayString();

            switch (full) {
                case "System.Guid": return new Scalar("global::System.Guid", "WriteGuid", "ReadGuid", 16);
                case "System.UInt128": return new Scalar("global::System.UInt128", "WriteUInt128", "ReadUInt128", 16);
                case "Puck.Maths.FixedQ4816": return new Fixed(1);
                case "Puck.Maths.FixedVector3": return new Fixed(3);
                case "Puck.Maths.FixedQuaternion": return new Fixed(4);
                case "System.Numerics.Vector3": return new Presentation("global::System.Numerics.Vector3", "WriteVector", "ReadFiniteVector", 12);
                case "System.Numerics.Quaternion": return new Presentation("global::System.Numerics.Quaternion", "WriteQuaternion", "ReadFiniteQuaternion", 16);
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

                return new Nested(Name(type), min, fixedBytes, IsDeltaRecord(type));
            }
            if ((type is INamedTypeSymbol named) && (named.IsTupleType || IsShape(named, out _))) {
                var shape = ResolveShape(named, member);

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
                if (ArgumentValue<int>(inlineAttribute, 0) is not { } length) {
                    Report(Malformed, member?.Symbol ?? owner, "InlineArray", type.Name, "its length");
                    return null;
                }
                return new InlineArray(elementForm, Name(type), Name(element), length);
            }
            if ((type is INamedTypeSymbol { TypeArguments.Length: 2 } map) && (map.OriginalDefinition.ToDisplayString() is "System.Collections.Generic.Dictionary<TKey, TValue>" or "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>")) {
                if (member is not { Cap: > 0 }) {
                    Report(NoCap, member?.Symbol ?? owner, member?.Name ?? owner.Name, owner.Name);
                    return null;
                }

                var keyForm = ResolveUnchecked(map.TypeArguments[0], ElementOf(member, map.TypeArguments[0]), owner);
                var valueForm = ResolveUnchecked(map.TypeArguments[1], ElementOf(member, map.TypeArguments[1]), owner);

                return ((keyForm is null) || (valueForm is null)) ? null : new Map(keyForm, valueForm, Name(map.TypeArguments[0]), Name(map.TypeArguments[1]), member.Cap);
            }
            if (CollectionOf(type) is { } collection) {
                if (member is not { Cap: > 0 } and not { Count: > 0 }) {
                    Report(NoCap, member?.Symbol ?? owner, member?.Name ?? owner.Name, owner.Name);
                    return null;
                }

                var elementForm = ResolveUnchecked(collection.Element, ElementOf(member, collection.Element), owner);

                if (elementForm is null) {
                    return null;
                }
                return new Collection(collection.Kind, elementForm, Name(collection.Element), member.Cap, (member.Count > 0) ? member.Count : -1, member.Count16);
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
                "System.Collections.Generic.List<T>" => (CollectionKind.MutableList, named.TypeArguments[0]),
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
            var codec = Argument<INamedTypeSymbol>(attribute, codecIndex);
            var write = Argument<string>(attribute, codecIndex + 1);
            var read = Argument<string>(attribute, codecIndex + 2);
            var size = Argument<string>(attribute, codecIndex + 3);

            if ((attribute.ConstructorArguments.Length != codecIndex + 5) || (codec is null) || (write is null) || (read is null) || (size is null) ||
                (ArgumentValue<int>(attribute, codecIndex + 4) is not { } minimum)) {
                Report(Malformed, member?.Symbol ?? owner, "WireLeaf", member?.Name ?? owner.Name, "its codec, writer, reader, sizer and minimum size");
                return null;
            }
            var readCodec = Named(attribute, "ReadCodec") as INamedTypeSymbol ?? codec;
            var writer = LeafWriter(codec, write);
            var reader = readCodec.GetMembers(read).OfType<IMethodSymbol>().FirstOrDefault(static method => method.IsStatic && (method.Parameters.Length >= 1) && (method.Parameters[0].Type.Name == "WireReader") && (method.Parameters[0].RefKind == RefKind.Ref));
            var sizer = codec.GetMembers(size).OfType<IMethodSymbol>().FirstOrDefault(static method => method.IsStatic && (method.Parameters.Length == 1) && (method.ReturnType.SpecialType == SpecialType.System_Int32));

            if ((writer is null) || (reader is null) || (sizer is null) || (minimum < 0)) {
                Report(BadDeclaration, member?.Symbol ?? owner, member?.Name ?? owner.Name, owner.Name, $"the leaf codec '{codec.Name}.{write}' / '{readCodec.Name}.{read}' / '{codec.Name}.{size}' is not a static writer, reader and int sizer with a minimum size");
                return null;
            }

            var takesField = (reader.Parameters.Length >= 2) && (reader.Parameters[1].Name == "field") && (reader.Parameters[1].Type.SpecialType == SpecialType.System_String);

            return new Leaf(Name(codec) + "." + write, Name(readCodec) + "." + read, takesField, Name(type), Name(codec) + "." + size, minimum);
        }
        private static IMethodSymbol? LeafWriter(INamedTypeSymbol codec, string write) =>
            codec.GetMembers(write).OfType<IMethodSymbol>().FirstOrDefault(static method => method.IsStatic && (method.Parameters.Length == 2) && (method.Parameters[0].Type.Name == "WireWriter"));
        // Called only for an assembly leaf MakeLeaf accepted, whose codec and writer therefore resolve.
        private static bool LeafHandlesNull(AttributeData attribute, ITypeSymbol underlying) {
            if ((Argument<INamedTypeSymbol>(attribute, 1) is not { } codec) || (Argument<string>(attribute, 2) is not { } write) || (LeafWriter(codec, write) is not { } writer)) {
                return false;
            }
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
                m_nested[type] = new Nested(Name(type), 1, -1, deltas: false);
                return (1, -1);
            }

            var shape = new Builder(compilation, quiet: true, nested: m_nested).ResolveShape(type);
            var sent = (shape is null) ? [] : shape.Sent.ToList();
            var result = new Nested(Name(type), MembersMin(sent), MembersFixed(sent), IsDeltaRecord(type));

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

            var self = Name(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated));
            var record = Attribute(type, "WireRecordAttribute")!;
            var cases = UnionCases(type);
            var deltas = (cases.Count == 0) && (Named(record, "Deltas") is true);
            var contract = deltas ? $"global::Puck.Networking.IWireDeltaRecord<{self}>" : $"global::Puck.Networking.IWireRecord<{self}>";

            for (var index = 0; index < chain.Count; index++) {
                code.Open(Keyword(chain[index]) + " " + chain[index].Name + ((index == chain.Count - 1) ? " : " + contract : string.Empty));
            }

            var hides = (type.BaseType is { } baseType) && IsRecordType(baseType);

            if (cases.Count > 0) {
                EmitUnion(type, self, cases, code);
            } else if (ResolveShape(type) is { } shape) {
                foreach (var member in shape.Members.Where(member => member.SharesMask && (shape.Members.IndexOf(member) == 0))) {
                    Report(BadDeclaration, member.Symbol, member.Name, type.Name, "the first member has no member before it to share a mask bit with");
                }

                var check = Named(record, "Check") as string;

                if ((check is not null) && !type.GetMembers(check).OfType<IMethodSymbol>().Any(static method => method.IsStatic && (method.Parameters.Length == 2) && (method.Parameters[0].RefKind == RefKind.Ref))) {
                    Report(BadDeclaration, type, type.Name, type.Name, $"no static method '{check}(ref WireReader, in {type.Name})' checks it");
                    check = null;
                }
                EmitRecord(type, self, shape, hides, deltas, check, code);
                if (Named(record, "Walk") is INamedTypeSymbol visitor) {
                    EmitWalk(type, self, shape, visitor, code);
                }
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

                if (ArgumentValue<byte>(tagAttribute, 0) is not { } tag) {
                    Report(Malformed, @case, "WireTag", @case.Name, "its tag");
                    continue;
                }

                if (tags.TryGetValue(tag, out var holder)) {
                    Report(BadCase, @case, @case.Name, type.Name, $"repeats tag {tag}, which '{holder.Name}' carries");
                    continue;
                }
                tags[tag] = @case;
                tagged.Add((tag, Name(@case)));
            }

            string Dispatch(string value, Func<string, string> arm, string fallback) =>
                string.Join(string.Empty, tagged.Select(@case => $"{@case.Name} w_case => {arm(@case.Name)},\n")) + $"_ => {fallback},";
            var missing = $"throw new global::System.InvalidOperationException(\"{type.Name} has no wire case for \" + value?.GetType().Name)";

            Doc(code, "Gets how many members the union sends: its case, as one.");
            code.Line("public static int MemberCount => 1;");
            Doc(code, "Writes the union's case: its tag, then the case.", ("writer", "The writer."), ("value", "The value."));
            code.Open($"public static void Write(global::Puck.Networking.WireWriter writer, in {self} value)");
            code.Open("switch (value)");
            foreach (var (tag, name) in tagged) {
                code.Line($"case {name} w_case: writer.WriteByte({tag}); {name}.Write(writer, w_case); break;");
            }
            code.Line($"default: {missing};");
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
            code.Line($"public static int Size(in {self} value) => value switch {{ {Dispatch("value", name => $"1 + {name}.Size(w_case)", missing)} }};");
            Doc(code, "Returns whether two values are the same case with equal members.", ("left", "The first value."), ("right", "The second value."));
            code.Open($"public static bool WireEquals(in {self} left, in {self} right)");
            code.Open("return (left, right) switch");
            foreach (var (_, name) in tagged) {
                code.Line($"({name} w_left, {name} w_right) => {name}.WireEquals(w_left, w_right),");
            }
            code.Line("_ => false,");
            code.Close(";");
            code.Close();
            EmitDigests(self, code, members: null);
            Doc(code, "Appends the union's text form: its case's.", ("text", "The text."), ("value", "The value."));
            code.Line($"public static void AppendText(global::System.Text.StringBuilder text, in {self} value) {{ _ = value switch {{ {Dispatch("value", name => $"Text(text, w_case)", missing)} }}; }}");
            foreach (var (_, name) in tagged) {
                code.Line($"private static bool Text(global::System.Text.StringBuilder text, {name} value) {{ {name}.AppendText(text, value); return true; }}");
            }
        }

        private void EmitRecord(INamedTypeSymbol type, string self, Shape shape, bool hides, bool deltas, string? check, Code code) {
            var sent = shape.Sent.ToList();
            var @new = hides ? "new " : string.Empty;
            var block = BlockBytes(type, shape);

            Doc(code, "Gets how many members the record sends.");
            code.Line($"public static {@new}int MemberCount => {sent.Count.ToString(CultureInfo.InvariantCulture)};");

            // Write
            var table = ((sent.Count == 1) && (shape.Members.Count == 1) && (sent[0].Form is Collection { Exact: < 0, Kind: not CollectionKind.List } tableForm)) ? tableForm : null;

            Doc(code, "Writes the record in its wire form.", ("writer", "The writer."), ("value", "The value."));
            code.Open($"public static void Write(global::Puck.Networking.WireWriter writer, in {self} value)");
            if (block > 0) {
                code.Line($"writer.WriteRaw(new global::System.ReadOnlySpan<{self}>(in value));");
            } else if (table is not null) {
                code.Line($"WriteTable(writer, {Span(table, "value." + sent[0].Name)});");
            } else {
                WriteMembers(sent, member => "value." + member.Access, code);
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
                code.Line($"var w_result = w_block.IsEmpty ? default : global::System.Runtime.InteropServices.MemoryMarshal.Read<{self}>(w_block);");
            } else {
                var locals = ReadMembers(sent, code);

                code.Line("var w_result = " + Construct(shape, self, locals) + ";");
            }
            ReturnChecked(check, code);
            code.Close();

            // Size
            Doc(code, "Returns the bytes Write writes for a value.", ("value", "The value."));
            code.Open($"public static int Size(in {self} value)");
            if (block > 0) {
                code.Line($"return {block};");
            } else {
                code.Line("var w_size = 0;");
                SizeMembers(sent, member => "value." + member.Access, code);
                code.Line("return w_size;");
            }
            code.Close();

            // Equality
            Doc(code, "Returns whether two values have equal sent members, comparing collections by content.", ("left", "The first value."), ("right", "The second value."));
            code.Open($"public static bool WireEquals(in {self} left, in {self} right)");
            code.Line("return " + (sent.Count == 0 ? "true" : string.Join("\n            && ", sent.Select(member => Same(member.Form, "left." + member.Access, "right." + member.Access)))) + ";");
            code.Close();

            EmitDigests(self, code, sent);
            EmitText(type, self, sent, code);
            if (deltas) {
                EmitDeltas(shape, self, sent, check, code);
            }
            if (sent.Any(static member => member.Lossy)) {
                EmitPresentation(shape, self, sent, @new, code);
            }
        }
        private static void ReturnChecked(string? check, Code code) {
            if (check is not null) {
                code.Line($"if (!reader.Failed) {{ {check}(ref reader, in w_result); }}");
            }
            code.Line("return w_result;");
        }

        // The digest of the whole record and of each sent member alone, both over the encoding Write writes.
        private void EmitDigests(string self, Code code, List<Member>? members) {
            Doc(code, "Returns the digest of the record's canonical bytes.", ("scratch", "The writer the record is encoded into; its contents are replaced."), ("value", "The value."));
            code.Open($"public static ulong Digest(global::Puck.Networking.WireWriter scratch, in {self} value)");
            code.Line("global::System.ArgumentNullException.ThrowIfNull(scratch);");
            code.Line("scratch.Reset();");
            code.Line("Write(scratch, value);");
            code.Line($"return {Support}.Digest(scratch);");
            code.Close();
            Doc(code, "Fills one digest per sent member, in wire order, each over that member's encoding alone.", ("scratch", "The writer each member is encoded into; its contents are replaced."), ("value", "The value."), ("digests", "The digests, MemberCount long."));
            code.Open($"public static void MemberDigests(global::Puck.Networking.WireWriter scratch, in {self} value, global::System.Span<ulong> digests)");
            code.Line("global::System.ArgumentNullException.ThrowIfNull(scratch);");
            code.Line("var writer = scratch;");
            if (members is null) {
                code.Line("digests[0] = Digest(scratch, value);");
            } else {
                for (var index = 0; index < members.Count; index++) {
                    code.Line("writer.Reset();");
                    Write(members[index].Form, "value." + members[index].Access, members[index].Field, code);
                    code.Line($"digests[{index.ToString(CultureInfo.InvariantCulture)}] = {Support}.Digest(writer);");
                }
            }
            code.Close();
        }

        // The text form: each sent member by name in braces, and the type's ToString through it (a record's PrintMembers).
        private void EmitText(INamedTypeSymbol type, string self, List<Member> sent, Code code) {
            Doc(code, "Appends the record's text form: each sent member by name, in wire order, in invariant notation.", ("text", "The text."), ("value", "The value."));
            code.Open($"public static void AppendText(global::System.Text.StringBuilder text, in {self} value)");
            code.Line("global::System.ArgumentNullException.ThrowIfNull(text);");
            code.Line("text.Append(\"{ \");");
            code.Line("AppendMembers(text, value);");
            code.Line("text.Append(\" }\");");
            code.Close();
            code.Open($"private static void AppendMembers(global::System.Text.StringBuilder text, in {self} value)");
            for (var index = 0; index < sent.Count; index++) {
                code.Line($"text.Append(\"{((index == 0) ? string.Empty : ", ")}{sent[index].Name} = \");");
                Text(sent[index].Form, "value." + sent[index].Access, code);
            }
            code.Close();

            var declares = (string name) => type.GetMembers(name).OfType<IMethodSymbol>().Any(static method => !method.IsImplicitlyDeclared);

            if (type.IsRecord) {
                // A record's synthesized ToString prints through PrintMembers; a sealed or struct record with no record
                // base declares it private.
                var plain = (type.TypeKind == TypeKind.Struct) || (type.IsSealed && (type.BaseType?.SpecialType == SpecialType.System_Object));

                if (plain && !declares("PrintMembers")) {
                    code.Line("private bool PrintMembers(global::System.Text.StringBuilder builder) { AppendMembers(builder, this); return true; }");
                }
            } else if (!declares("ToString")) {
                Doc(code, "Returns the record's text form.");
                code.Line($"public override {(type.TypeKind == TypeKind.Struct ? "readonly " : string.Empty)}string ToString() {{ var w_text = new global::System.Text.StringBuilder(\"{type.Name} \"); AppendText(w_text, this); return w_text.ToString(); }}");
            }
        }
        private void Text(Form form, string value, Code code) {
            switch (form) {
                case Bool:
                    code.Line($"text.Append({value} ? \"true\" : \"false\");");
                    break;
                case Scalar or Fixed or Presentation or EnumForm or Leaf:
                    code.Line($"text.Append({Invariant}, $\"{{{value}}}\");");
                    break;
                case StringForm:
                    code.Line($"{Support}.AppendString(text, {value});");
                    break;
                case Optional optional: {
                    var present = Local("present");

                    code.Open($"if ({value} is {{ }} {present})");
                    Text(optional.Inner, present, code);
                    code.Close();
                    code.Line("else { text.Append(\"null\"); }");
                    break;
                }
                case Nested nested:
                    code.Line($"{nested.Type}.AppendText(text, {value});");
                    break;
                case Inline inline: {
                    var local = Local("shape");
                    var members = inline.Shape.Sent.ToList();

                    code.Open(string.Empty);
                    code.Line($"var {local} = {value};");
                    code.Line("text.Append(\"(\");");
                    for (var index = 0; index < members.Count; index++) {
                        if (index > 0) { code.Line("text.Append(\", \");"); }
                        if (inline.Shape.RequireClassification) { code.Line($"text.Append(\"{members[index].Name} = \");"); }
                        Text(members[index].Form, local + "." + members[index].Access, code);
                    }
                    code.Line("text.Append(\")\");");
                    code.Close();
                    break;
                }
                case Collection collection: {
                    var (count, item, prelude) = Elements(collection, value);
                    var index = Local("index");

                    code.Open(string.Empty);
                    prelude(code);
                    code.Line("text.Append('[');");
                    code.Open($"for (var {index} = 0; {index} < {count}; {index}++)");
                    code.Line($"if ({index} > 0) {{ text.Append(\", \"); }}");
                    Text(collection.Element, item(index), code);
                    code.Close();
                    code.Line("text.Append(']');");
                    code.Close();
                    break;
                }
                case InlineArray inlineArray: {
                    var copy = Local("array");
                    var span = Local("span");
                    var index = Local("index");

                    code.Open(string.Empty);
                    code.Line($"var {copy} = {value};");
                    code.Line($"global::System.ReadOnlySpan<{inlineArray.ElementType}> {span} = {copy};");
                    code.Line("text.Append('[');");
                    code.Open($"for (var {index} = 0; {index} < {span}.Length; {index}++)");
                    code.Line($"if ({index} > 0) {{ text.Append(\", \"); }}");
                    Text(inlineArray.Element, $"{span}[{index}]", code);
                    code.Close();
                    code.Line("text.Append(']');");
                    code.Close();
                    break;
                }
                case Map map: {
                    var source = Local("map");
                    var key = Local("key");

                    code.Open(string.Empty);
                    code.Line($"var {source} = (global::System.Collections.Generic.IReadOnlyDictionary<{map.KeyType}, {map.ValueType}>?){value};");
                    code.Line("text.Append('{');");
                    code.Open($"foreach (var {key} in {Support}.SortedKeys({source}, {map.Comparer}))");
                    code.Line("text.Append(' ');");
                    Text(map.Key, key, code);
                    code.Line("text.Append(\": \");");
                    Text(map.Value, $"{source}![{key}]", code);
                    code.Close();
                    code.Line("text.Append(\" }\");");
                    code.Close();
                    break;
                }
                case Checked @checked:
                    Text(@checked.Inner, value, code);
                    break;
            }
        }
        // How a collection's elements are counted and reached: a list through its indexer, anything else through a span
        // the prelude declares.
        private (string Count, Func<string, string> Item, Action<Code> Prelude) Elements(Collection collection, string value) {
            if (collection.Kind == CollectionKind.List) {
                var list = Local("list");

                return ($"({list}?.Count ?? 0)", index => $"{list}![{index}]", code => code.Line($"var {list} = (global::System.Collections.Generic.IReadOnlyList<{collection.ElementType}>?){value};"));
            }

            var span = Local("elements");

            return ($"{span}.Length", index => $"{span}[{index}]", code => code.Line($"global::System.ReadOnlySpan<{collection.ElementType}> {span} = {Span(collection, value)};"));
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
                    code.Line($"{Support}.Require(\"{field}\", {string.Format(CultureInfo.InvariantCulture, enumForm.Valid, raw)}, \"holds an enum value its type does not declare\");");
                    code.Line($"writer.{enumForm.Underlying.Write}({raw});");
                    break;
                }
                case StringForm { Utf16: true } stringForm:
                    code.Line($"{Support}.Require(\"{field}\", (({value})?.Length ?? 0) <= {stringForm.Cap / 2}, \"holds more UTF-16 code units than its cap\");");
                    code.Line($"writer.WriteUtf16String({value});");
                    break;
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
                    WriteMembers(inline.Shape.Sent.ToList(), member => local + "." + member.Access, code);
                    code.Close();
                    break;
                }
                case Collection { Kind: CollectionKind.List } list: {
                    var items = Local("list");
                    var index = Local("index");
                    var count = Local("count");

                    code.Open(string.Empty);
                    code.Line($"var {items} = (global::System.Collections.Generic.IReadOnlyList<{list.ElementType}>?){value};");
                    code.Line($"var {count} = {items}?.Count ?? 0;");
                    if (list.Exact >= 0) {
                        code.Line($"{Support}.RequireCount(\"{field}\", {count}, {list.Exact});");
                    } else {
                        code.Line($"{Support}.RequireCount(\"{field}\", {count}, {list.Cap});");
                        code.Line(list.WriteCount(count));
                    }
                    if (list.Element is Bool) {
                        Report(BadDeclaration, null, field, field, "a list of booleans has no packed form; use an array");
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
                case Map map: {
                    var source = Local("map");
                    var keys = Local("keys");
                    var key = Local("key");

                    code.Open(string.Empty);
                    code.Line($"var {source} = (global::System.Collections.Generic.IReadOnlyDictionary<{map.KeyType}, {map.ValueType}>?){value};");
                    code.Line($"{Support}.RequireCount(\"{field}\", {source}?.Count ?? 0, {map.Cap});");
                    code.Line($"var {keys} = {Support}.SortedKeys({source}, {map.Comparer});");
                    code.Line($"writer.WriteArrayCount({keys}.Length);");
                    code.Open($"foreach (var {key} in {keys})");
                    Write(map.Key, key, field, code);
                    Write(map.Value, $"{source}![{key}]", field, code);
                    code.Close();
                    code.Close();
                    break;
                }
                case Leaf leaf:
                    code.Line($"{leaf.Write}(writer, {value});");
                    break;
                case Checked @checked:
                    code.Line($"{Support}.Require(\"{field}\", {@checked.Predicate}({value}), \"holds a value its wire check refuses\");");
                    Write(@checked.Inner, value, field, code);
                    break;
            }
        }
        private static string Span(Collection collection, string value) => collection.Kind switch {
            CollectionKind.Memory => $"{value}.Span",
            CollectionKind.MutableList => $"global::System.Runtime.InteropServices.CollectionsMarshal.AsSpan({value})",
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
                code.Line(collection.WriteCount($"{elements}.Length"));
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
            if ((element is Scalar { Type: "byte" }) && (exact < 0)) {
                code.Line($"writer.WriteBytes({span});");
                return;
            }
            if ((element is Scalar { Type: "sbyte" }) && (exact < 0)) {
                code.Line($"writer.WriteBytes(global::System.Runtime.InteropServices.MemoryMarshal.AsBytes({span}));");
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
                    code.Line($"var {local} = reader.{(stringForm.Utf16 ? "ReadUtf16String" : "ReadString")}(\"{field}\", {stringForm.Cap});");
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
                    if (inline.Shape.Check is { } shapeCheck) {
                        code.Line($"if (!reader.Failed) {{ {shapeCheck}(ref reader, in {local}); }}");
                    }
                    break;
                }
                case Collection collection: {
                    var items = Local("items");
                    var count = (collection.Exact >= 0) ? collection.Exact.ToString(CultureInfo.InvariantCulture) : Local("count");

                    if (collection.Exact < 0) {
                        code.Line((collection.Element is Bool)
                            ? $"var {count} = reader.ReadFittingBitCount(\"{field}\", {collection.Cap}{collection.WidthArgument});"
                            : $"var {count} = reader.ReadFittingCount(\"{field}\", {collection.Cap}, {collection.Element.MinBytes}{collection.WidthArgument});");
                    }
                    code.Line($"var {items} = ({count} == 0) ? global::System.Array.Empty<{collection.ElementType}>() : ({NewArray(collection.ElementType, count)});");
                    ReadElements(collection.Element, items, field, code);
                    code.Line($"var {local} = {Wrap(collection, items)};");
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
                case Map map: {
                    var count = Local("count");
                    var index = Local("index");

                    code.Line($"var {count} = reader.ReadFittingCount(\"{field}\", {map.Cap}, {map.Key.MinBytes + map.Value.MinBytes});");
                    code.Line($"var {local} = new global::System.Collections.Generic.Dictionary<{map.KeyType}, {map.ValueType}>({count});");
                    code.Line($"{map.KeyType} {local}last = default!;");
                    code.Open($"for (var {index} = 0; ({index} < {count}) && !reader.Failed; {index}++)");
                    var key = Read(map.Key, field, code);
                    var item = Read(map.Value, field, code);

                    // One encoding per value: keys strictly ascend.
                    code.Line($"if (!reader.Failed && ((({index} > 0) && ({map.Comparer}.Compare({local}last, {key}) >= 0)) || !{local}.TryAdd({key}, {item}))) {{ reader.Fail({Refusal}.PayloadMalformed, \"{field} keys are not strictly ascending\"); }}");
                    code.Line($"{local}last = {key};");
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
        private static string Wrap(Collection collection, string items) => collection.Kind switch {
            CollectionKind.Immutable => $"global::System.Collections.Immutable.ImmutableArray.Create({items})",
            CollectionKind.Memory => $"new global::System.ReadOnlyMemory<{collection.ElementType}>({items})",
            CollectionKind.MutableList => $"new global::System.Collections.Generic.List<{collection.ElementType}>({items})",
            _ => items,
        };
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
            if (element is Scalar { Type: "byte" }) {
                code.Line($"reader.ReadFixedBytes({span}.Length).CopyTo({span});");
                return;
            }
            if (element is Scalar { Type: "sbyte" }) {
                code.Line($"reader.ReadFixedBytes({span}.Length).CopyTo(global::System.Runtime.InteropServices.MemoryMarshal.AsBytes((global::System.Span<sbyte>){span}));");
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
                case StringForm stringForm:
                    code.Line($"w_size += {Support}.{(stringForm.Utf16 ? "Utf16StringSize" : "StringSize")}({value});");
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
                    SizeMembers(inline.Shape.Sent.ToList(), member => local + "." + member.Access, code);
                    code.Close();
                    break;
                }
                case Collection collection: {
                    var index = Local("index");

                    code.Open(string.Empty);
                    if (collection.Exact < 0) {
                        code.Line($"w_size += {collection.CountBytes};");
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
                case Map map: {
                    var source = Local("map");
                    var pair = Local("pair");

                    code.Open(string.Empty);
                    code.Line("w_size += 4;");
                    code.Line($"var {source} = (global::System.Collections.Generic.IReadOnlyDictionary<{map.KeyType}, {map.ValueType}>?){value};");
                    code.Open($"if ({source} is not null)");
                    code.Open($"foreach (var {pair} in {source})");
                    Size(map.Key, $"{pair}.Key", code);
                    Size(map.Value, $"{pair}.Value", code);
                    code.Close();
                    code.Close();
                    code.Close();
                    break;
                }
                case Leaf leaf:
                    code.Line($"w_size += {leaf.Size}({value});");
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

        private static string Word(string value) => $"global::System.BitConverter.SingleToInt32Bits({value})";
        private static string[] Components(Presentation form) => form.MinBytes == 12 ? ["X", "Y", "Z"] : ["X", "Y", "Z", "W"];

        private string Same(Form form, string left, string right) => form switch {
            Scalar { Read: "ReadSingle" } => $"({Word(left)} == {Word(right)})",
            Presentation pose => "(" + string.Join(" && ", Components(pose).Select(axis => $"({Word(left + "." + axis)} == {Word(right + "." + axis)})")) + ")",
            Nested nested => $"{nested.Type}.WireEquals({left}, {right})",
            Inline inline => "(" + string.Join(" && ", inline.Shape.Sent.Select(member => Same(member.Form, left + "." + member.Access, right + "." + member.Access)).DefaultIfEmpty("true")) + ")",
            Collection { Kind: CollectionKind.List } list => $"{Support}.Same<{list.ElementType}>({left}, {right}{ElementComparison(list.Element)})",
            Collection collection => $"{Support}.Same<{collection.ElementType}>({Span(collection, left)}, {Span(collection, right)}{ElementComparison(collection.Element)})",
            Optional optional when Deep(optional.Inner) => OptionalSame(optional, left, right),
            Map map => $"{Support}.Same<{map.KeyType}, {map.ValueType}>({left}, {right}{ElementComparison(map.Value)})",
            Checked @checked => Same(@checked.Inner, left, right),
            _ => $"global::System.Collections.Generic.EqualityComparer<{TypeOf(form)}>.Default.Equals({left}, {right})",
        };
        // An array of `count` elements of a type that may itself be an array: C# puts the length in the first rank
        // (`new long[count][]`), before the element type's own ranks.
        private static string NewArray(string elementType, string count) {
            var rank = -1;

            for (int index = 0, depth = 0; (index < elementType.Length) && (rank < 0); index++) {
                switch (elementType[index]) {
                    case '(' or '<': depth++; break;
                    case ')' or '>': depth--; break;
                    case '[' when depth == 0: rank = index; break;
                }
            }
            if (rank < 0) { return $"new {elementType}[{count}]"; }

            // An array creation cannot spell a nullable inner rank (new T[n][]? parses as a conditional), so a jagged
            // element whose inner array is nullable is created unannotated and cast to its annotated type.
            var ranks = elementType.Substring(rank);
            var created = $"new {elementType.Substring(0, rank)}[{count}]{ranks.Replace("?", string.Empty)}";

            return (ranks.IndexOf('?') < 0) ? created : $"(({elementType}[]){created})";
        }
        // Whether a value's own equality would not compare what it holds, so a comparison must descend into it.
        private static bool Deep(Form form) => Unchecked(form) switch {
            Collection or Nested or Inline or Map or Presentation or Scalar { Read: "ReadSingle" } => true,
            Optional optional => Deep(optional.Inner),
            _ => false,
        };
        private string ElementComparison(Form element) {
            if (!Deep(element)) { return string.Empty; }

            var a = Local("a");
            var b = Local("b");

            return $", static ({a}, {b}) => {Same(element, a, b)}";
        }
        private string OptionalSame(Optional optional, string left, string right) {
            var l = Local("l");
            var r = Local("r");

            return $"((({left}) is {{ }} {l}) ? ((({right}) is {{ }} {r}) && {Same(optional.Inner, l, r)}) : (({right}) is null))";
        }
        private static string TypeOf(Form form) => form switch {
            Bool => "bool",
            Scalar scalar => scalar.Type,
            Fixed { Lanes: 1 } => "global::Puck.Maths.FixedQ4816",
            Fixed { Lanes: 3 } => "global::Puck.Maths.FixedVector3",
            Fixed => "global::Puck.Maths.FixedQuaternion",
            Presentation presentation => presentation.Type,
            EnumForm enumForm => enumForm.Type,
            StringForm => "string",
            Optional optional => optional.Type,
            InlineArray inlineArray => inlineArray.Type,
            Leaf leaf => leaf.Type,
            _ => "object",
        };

        // ---- deltas ----

        private void EmitDeltas(Shape shape, string self, List<Member> sent, string? check, Code code) {
            var groups = new List<List<Member>>();
            var access = new Dictionary<Member, string>();
            var composites = new List<(Member Member, Member[] Parts)>();

            // Inline shapes and differenced float vectors contribute their lanes directly to the enclosing mask.
            // Rebuild them inside out from those same lanes, applying the checks of a whole read.
            void Include(Member member, string path, bool share) {
                var form = Unchecked(member.Form);
                if (member.Delta == DeltaForm.Nested && form is Inline inline) {
                    var parts = inline.Shape.Sent.ToArray();
                    for (var i = 0; i < parts.Length; i++) {
                        Include(parts[i], path + "." + parts[i].Access, i == 0 ? share : parts[i].SharesMask);
                    }
                    composites.Add((member, parts));
                } else if (member.Delta == DeltaForm.Difference && form is Presentation pose) {
                    var parts = Components(pose).Select(axis => new Member(axis, member.Type, member.Symbol, null) {
                        Form = new Scalar("float", "WriteSingle", "ReadSingle", 4), Delta = DeltaForm.Difference,
                    }).ToArray();
                    for (var i = 0; i < parts.Length; i++) { Include(parts[i], path + "." + parts[i].Name, i == 0 && share); }
                    composites.Add((member, parts));
                } else if (share && groups.Count > 0) {
                    groups[groups.Count - 1].Add(member);
                } else {
                    groups.Add([member]);
                }
                access[member] = path;
            }
            foreach (var member in sent) { Include(member, member.Access, member.SharesMask); }

            var maskBytes = (groups.Count + 7) / 8;

            Doc(code, "Writes the difference of a value from a baseline: a mask of the members that changed, then each changed member in its delta form. ReadDelta against the same baseline gives the value back exactly.", ("writer", "The writer."), ("baseline", "The value the reader holds."), ("value", "The value."));
            code.Open($"public static void WriteDelta(global::Puck.Networking.WireWriter writer, in {self} baseline, in {self} value)");
            if (groups.Count > 0) {
                code.Line($"global::System.Span<byte> w_mask = stackalloc byte[{maskBytes}];");
                code.Line("w_mask.Clear();");
                for (var group = 0; group < groups.Count; group++) {
                    var changed = string.Join(" || ", groups[group].Select(member => "!" + Same(member.Form, "baseline." + access[member], "value." + access[member])));

                    code.Line($"if ({changed}) {{ w_mask[{group / 8}] |= {1 << (group % 8)}; }}");
                }
                code.Line("writer.WriteBytes(w_mask);");
                for (var group = 0; group < groups.Count; group++) {
                    var members = groups[group];

                    if ((members.Count == 1) && (members[0].Form is Bool)) { continue; }
                    code.Open($"if ((w_mask[{group / 8}] & {1 << (group % 8)}) != 0)");
                    foreach (var member in members) {
                        WriteDeltaMember(member, access[member], code);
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

                    code.Line($"var {local} = ({bit}) ? !baseline.{access[members[0]]} : baseline.{access[members[0]]};");
                    locals[members[0]] = local;
                    continue;
                }
                foreach (var member in members) {
                    var local = Local("member");

                    code.Line($"var {local} = baseline.{access[member]};");
                    locals[member] = local;
                }
                code.Open($"if ({bit})");
                foreach (var member in members) {
                    code.Line($"{locals[member]} = {ReadDeltaMember(member, access[member], code)};");
                }
                code.Close();
            }
            foreach (var (member, parts) in composites) {
                var local = Local("composite");
                locals[member] = local;
                if (Unchecked(member.Form) is Inline inline) {
                    code.Line($"var {local} = {Construct(inline.Shape, Name(inline.Shape.Type), locals)};");
                    if (inline.Shape.Check is { } shapeCheck) {
                        code.Line($"if (!reader.Failed) {{ {shapeCheck}(ref reader, in {local}); }}");
                    }
                } else {
                    code.Line($"var {local} = new {Name(member.Type)}({string.Join(", ", parts.Select(part => locals[part]))});");
                    var invalid = string.Join(" || ", parts.Select(part => $"!float.IsFinite({locals[part]})"));
                    code.Line($"if ({invalid}) {{ reader.Fail({Refusal}.PayloadMalformed, \"{member.Field} is not finite\"); }}");
                }
                if (member.Form is Checked predicate) {
                    code.Line($"if (!reader.Failed && !{predicate.Predicate}({local})) {{ reader.Fail({Refusal}.PayloadMalformed, \"{member.Field} is outside the values its wire check admits\"); }}");
                }
            }
            code.Line("var w_result = " + Construct(shape, self, locals) + ";");
            ReturnChecked(check, code);
            code.Close();
        }
        private void WriteDeltaMember(Member member, string access, Code code) {
            var form = Unchecked(member.Form);
            var baseline = "baseline." + access;
            var value = "value." + access;

            switch (member.Delta) {
                case DeltaForm.Difference when form is Scalar { Read: "ReadSingle" }:
                    code.Line($"writer.WriteZigZag((long){Word(value)} - {Word(baseline)});");
                    return;
                case DeltaForm.Difference:
                    foreach (var lane in DeltaLanes(form)) {
                        code.Line($"writer.WriteZigZag(unchecked((long){value}{lane} - (long){baseline}{lane}));");
                    }
                    return;
                case DeltaForm.Nested:
                    code.Line($"{((Nested)form).Type}.WriteDelta(writer, {baseline}, {value});");
                    return;
                case DeltaForm.Elements:
                    WriteElementDeltas((Collection)form, baseline, value, member.Field, code);
                    return;
                default:
                    Write(member.Form, value, member.Field, code);
                    return;
            }
        }
        // A counted collection of delta records: its count, then, when the count is the baseline's, a mask of the
        // elements that changed and their deltas; otherwise every element whole.
        private void WriteElementDeltas(Collection collection, string baseline, string value, string field, Code code) {
            var element = ((Nested)collection.Element).Type;
            var (baseCount, baseItem, basePrelude) = Elements(collection, baseline);
            var (count, item, prelude) = Elements(collection, value);
            var index = Local("index");
            var packed = Local("packed");

            code.Open(string.Empty);
            basePrelude(code);
            prelude(code);
            code.Line($"{Support}.RequireCount(\"{field}\", {count}, {collection.Cap});");
            code.Line(collection.WriteCount(count));
            code.Open($"if ({count} == {baseCount})");
            code.Open($"for (var {index} = 0; {index} < {count}; {index} += 8)");
            code.Line($"var {packed} = 0;");
            code.Line($"for (var {index}b = 0; ({index}b < 8) && (({index} + {index}b) < {count}); {index}b++) {{ if (!{element}.WireEquals({baseItem($"{index} + {index}b")}, {item($"{index} + {index}b")})) {{ {packed} |= 1 << {index}b; }} }}");
            code.Line($"writer.WriteByte((byte){packed});");
            code.Close();
            code.Open($"for (var {index} = 0; {index} < {count}; {index}++)");
            code.Line($"if (!{element}.WireEquals({baseItem(index)}, {item(index)})) {{ {element}.WriteDelta(writer, {baseItem(index)}, {item(index)}); }}");
            code.Close();
            code.Close();
            code.Open("else");
            code.Line($"for (var {index} = 0; {index} < {count}; {index}++) {{ {element}.Write(writer, {item(index)}); }}");
            code.Close();
            code.Close();
        }
        private string ReadDeltaMember(Member member, string access, Code code) {
            var form = Unchecked(member.Form);
            var baseline = "baseline." + access;
            string result;

            switch (member.Delta) {
                case DeltaForm.Difference: {
                    string Lane(string lane) => $"unchecked((long){baseline}{lane} + reader.ReadZigZag())";
                    string Scalar(string lane) => $"new global::Puck.Maths.FixedQ4816({Lane(lane)})";

                    result = Local("delta");
                    code.Line($"var {result} = " + form switch {
                        Fixed { Lanes: 1 } => Scalar(".Value"),
                        Fixed { Lanes: 3 } => $"new global::Puck.Maths.FixedVector3({Scalar(".X.Value")}, {Scalar(".Y.Value")}, {Scalar(".Z.Value")})",
                        Fixed => $"new global::Puck.Maths.FixedQuaternion({Scalar(".X.Value")}, {Scalar(".Y.Value")}, {Scalar(".Z.Value")}, {Scalar(".W.Value")})",
                        Scalar { Read: "ReadSingle" } => $"global::System.BitConverter.Int32BitsToSingle(unchecked((int)({Word(baseline)} + reader.ReadZigZag())))",
                        Scalar scalar => $"unchecked(({scalar.Type}){Lane(string.Empty)})",
                        _ => "default",
                    } + ";");
                    break;
                }
                case DeltaForm.Nested:
                    result = Local("delta");
                    code.Line($"var {result} = {((Nested)form).Type}.ReadDelta(ref reader, {baseline});");
                    break;
                case DeltaForm.Elements:
                    result = ReadElementDeltas((Collection)form, baseline, member.Field, code);
                    break;
                default:
                    return Read(member.Form, member.Field, code);
            }
            if (member.Form is Checked check) {
                code.Line($"if (!reader.Failed && !{check.Predicate}({result})) {{ reader.Fail({Refusal}.PayloadMalformed, \"{member.Field} is outside the values its wire check admits\"); }}");
            }
            return result;
        }
        private string ReadElementDeltas(Collection collection, string baseline, string field, Code code) {
            var element = ((Nested)collection.Element).Type;
            var (baseCount, baseItem, basePrelude) = Elements(collection, baseline);
            var count = Local("count");
            var items = Local("items");
            var index = Local("index");
            var bits = Local("bits");
            var local = Local("value");

            basePrelude(code);
            code.Line($"var {count} = reader.ReadCount(\"{field}\", 0, {collection.Cap}{collection.WidthArgument});");
            code.Line($"var {items} = ({count} == 0) ? global::System.Array.Empty<{element}>() : new {element}[{count}];");
            code.Open($"if ({count} == {baseCount})");
            code.Open($"for (var {index} = 0; ({index} < {count}) && !reader.Failed; {index} += 8)");
            code.Line($"var {bits} = reader.ReadBits(\"{field}\", global::System.Math.Min(8, {count} - {index}));");
            code.Line($"for (var {index}b = 0; ({index}b < 8) && (({index} + {index}b) < {count}); {index}b++) {{ {items}[{index} + {index}b] = (({bits} & (1 << {index}b)) != 0) ? {element}.ReadDelta(ref reader, {baseItem($"{index} + {index}b")}) : {baseItem($"{index} + {index}b")}; }}");
            code.Close();
            code.Close();
            code.Open($"else if (((long){count} * {collection.Element.MinBytes}) > reader.Remaining)");
            code.Line($"reader.Fail({Refusal}.PayloadTruncated, \"{field} declares \" + {count} + \" elements that cannot fit in what remains\");");
            code.Close();
            code.Open("else");
            code.Line($"for (var {index} = 0; ({index} < {count}) && !reader.Failed; {index}++) {{ {items}[{index}] = {element}.Read(ref reader); }}");
            code.Close();
            code.Line($"var {local} = {Wrap(collection, items)};");
            return local;
        }
        private static IEnumerable<string> DeltaLanes(Form form) => form switch {
            Fixed { Lanes: 1 } => [".Value"],
            Fixed { Lanes: 3 } => [".X.Value", ".Y.Value", ".Z.Value"],
            Fixed => [".X.Value", ".Y.Value", ".Z.Value", ".W.Value"],
            _ => [string.Empty],
        };

        // ---- presentation ----

        // The presentation codec: the record with each member that declares a lossy form in that form, and every other
        // member as the binary codec writes it.
        private void EmitPresentation(Shape shape, string self, List<Member> sent, string @new, Code code) {
            Doc(code, "Writes the record in its presentation form: each member that declares a lossy form in that form, every other member exactly.", ("writer", "The writer."), ("value", "The value."));
            code.Open($"public static void WritePresentation(global::Puck.Networking.WireWriter writer, in {self} value)");
            foreach (var run in Runs(sent)) {
                if (run.Bools || !run.Members[0].Lossy) {
                    WriteMembers(run.Members, member => "value." + member.Access, code);
                    continue;
                }
                foreach (var lane in DeltaLanes(Unchecked(run.Members[0].Form))) {
                    code.Line($"writer.WriteSingle((float)new global::Puck.Maths.FixedQ4816(value.{run.Members[0].Access}{lane}));");
                }
            }
            code.Close();
            Doc(code, "Reads a record WritePresentation wrote, refusing a lossy lane that is not finite.", ("reader", "The reader."));
            code.Open($"public static {@new}{self} ReadPresentation(ref global::Puck.Networking.WireReader reader)");

            var locals = new Dictionary<Member, string>();

            foreach (var run in Runs(sent)) {
                if (run.Bools || !run.Members[0].Lossy) {
                    foreach (var pair in ReadMembers(run.Members, code)) { locals[pair.Key] = pair.Value; }
                    continue;
                }

                var member = run.Members[0];
                var lanes = DeltaLanes(Unchecked(member.Form)).Select(_ => {
                    var lane = Local("lane");

                    code.Line($"var {lane} = reader.ReadSingle();");
                    code.Line($"if (!reader.Failed && !float.IsFinite({lane})) {{ reader.Fail({Refusal}.PayloadMalformed, \"{member.Field} carries a lane that is not finite\"); }}");
                    return $"(float.IsFinite({lane}) ? global::Puck.Maths.FixedQ4816.FromDouble({lane}) : default)";
                }).ToList();
                var local = Local("value");

                code.Line($"var {local} = " + Unchecked(member.Form) switch {
                    Fixed { Lanes: 1 } => lanes[0],
                    Fixed { Lanes: 3 } => $"new global::Puck.Maths.FixedVector3({lanes[0]}, {lanes[1]}, {lanes[2]})",
                    _ => $"new global::Puck.Maths.FixedQuaternion({lanes[0]}, {lanes[1]}, {lanes[2]}, {lanes[3]})",
                } + ";");
                locals[member] = local;
            }
            code.Line("return " + Construct(shape, self, locals) + ";");
            code.Close();
        }

        // ---- walk ----

        // The walk: every member, in declaration order, whose type meets the visitor method's constraints, descending
        // into a member that is a wire record struct and does not.
        private void EmitWalk(INamedTypeSymbol type, string self, Shape shape, INamedTypeSymbol visitor, Code code) {
            var method = visitor.GetMembers().OfType<IMethodSymbol>().FirstOrDefault(static method => (method.TypeParameters.Length == 1) && (method.Parameters.Length == 1) && (method.Parameters[0].RefKind == RefKind.Ref) && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, method.TypeParameters[0]));

            if (method is null) {
                Report(BadDeclaration, type, type.Name, type.Name, $"the walk's visitor '{visitor.Name}' has no method Visit<T>(ref T)");
                return;
            }

            var visits = new List<string>();

            Visit(type, shape, "value", method.TypeParameters[0], visits);
            Doc(code, "Visits, in declaration order, every member of the value the visitor's method admits: the one statement of that order.", ("value", "The value."), ("visitor", "The visitor."));
            code.Open($"public static void Walk<TVisitor>(ref {self} value, ref TVisitor visitor) where TVisitor : {Name(visitor)}, allows ref struct");
            foreach (var visit in visits) {
                code.Line($"visitor.{method.Name}(ref {visit});");
            }
            code.Close();
        }
        private void Visit(INamedTypeSymbol owner, Shape shape, string path, ITypeParameterSymbol parameter, List<string> visits) {
            foreach (var member in shape.Members) {
                var access = path + "." + member.Access;

                if (Admits(parameter, member.Type)) {
                    if (member.Symbol is not IFieldSymbol) {
                        Report(BadDeclaration, member.Symbol, member.Name, owner.Name, "a walked member must be a field, so the walk can pass it by reference");
                        continue;
                    }
                    visits.Add(access);
                } else if ((member.Type is INamedTypeSymbol { TypeKind: TypeKind.Struct } inner) && IsRecordType(inner) && (member.Symbol is IFieldSymbol) && (new Builder(compilation, quiet: true, nested: m_nested).ResolveShape(inner) is { } innerShape)) {
                    Visit(inner, innerShape, access, parameter, visits);
                }
            }
        }
        // Whether a type meets a method type parameter's constraints, with the parameter standing for the type in each.
        private bool Admits(ITypeParameterSymbol parameter, ITypeSymbol type) {
            if (parameter.HasValueTypeConstraint && !type.IsValueType) { return false; }
            foreach (var constraint in parameter.ConstraintTypes) {
                var required = (constraint is INamedTypeSymbol { IsGenericType: true } generic)
                    ? generic.OriginalDefinition.Construct([.. generic.TypeArguments.Select(argument => SymbolEqualityComparer.Default.Equals(argument, parameter) ? type : argument)])
                    : constraint;

                if (!type.AllInterfaces.Any(candidate => SymbolEqualityComparer.Default.Equals(candidate, required)) && !compilation.HasImplicitConversion(type, required)) {
                    return false;
                }
            }
            return true;
        }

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
