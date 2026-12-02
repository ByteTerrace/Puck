using System.Globalization;
using System.Text;

namespace Puck.SignedDistance;

// === The machine reader ===========================================================================================
// A sixth lowering, for a search the kernels and the host both run: a state machine of single-precision scalars and
// conditions, written once over the same closed node set and lowered to a C# struct and its static procedures (the host's
// reader) and to an HLSL struct and its functions (the kernels'), so the two run one rule. Every procedure takes the
// machine's state by reference (ref on the host, inout in a kernel) and runs its steps in order: a step binds a local, or
// sets a field of the state, under a condition when it names one, and the last may return a value. A field reads as
// `state.Name` on both targets, so a step reads the state as the steps before it left it. Both readers evaluate each
// operation in IEEE single precision: the host through float and MathF, a kernel through precise floats, which no
// compiler contracts into a fused multiply-add; a division may round differently on a device (its 2.5-ulp bound), so a
// decision that hinges on one may differ between them, never the rule. The Roslyn generator lowers the C# reader at
// build time (SdfFieldCatalogueGenerator, for a struct marked SdfFormulaMachineAttribute); the shader generator lowers
// the HLSL reader from the same object (the struct's generated GenerateHlsl).
internal partial class SdfFormula {
    // Whether the lowering in progress is the machine reader's single-precision one: a scalar is a float on both targets.
    [ThreadStatic]
    private static bool Single;

    // The operations a machine lowers: single-precision arithmetic and conditions, nothing the field's carriers alone hold.
    private static readonly HashSet<SdfFormulaOp> SingleOps = [
        SdfFormulaOp.Name, SdfFormulaOp.Literal, SdfFormulaOp.Constant, SdfFormulaOp.Add, SdfFormulaOp.Subtract, SdfFormulaOp.Multiply,
        SdfFormulaOp.Divide, SdfFormulaOp.Negate, SdfFormulaOp.Abs, SdfFormulaOp.Min, SdfFormulaOp.Max, SdfFormulaOp.Clamp,
        SdfFormulaOp.Equal, SdfFormulaOp.Less, SdfFormulaOp.LessEqual, SdfFormulaOp.Greater, SdfFormulaOp.GreaterEqual,
        SdfFormulaOp.And, SdfFormulaOp.Or, SdfFormulaOp.Not, SdfFormulaOp.Finite, SdfFormulaOp.Select,
    ];

    // Lowers a node, or names a type, as the machine reader does on one target.
    internal static string RenderSingle(SdfFormulaNode node, bool shader) => InSingle(() => Render(node, shader));
    internal static string SingleTypeName(SdfFormulaType type, bool shader) => InSingle(() => TypeName(type, shader));
    internal static string SingleLiteral(double value, bool shader) => InSingle(() => RenderLiteral(value, shader));

    private static string InSingle(Func<string> lower) {
        Single = true;
        try { return lower(); } finally { Single = false; }
    }
}

// A state machine both readers lower (the machine reader above): its fields, its exported constants and its procedures,
// each emitted in declaration order.
internal sealed class SdfFormulaMachine {
    private readonly List<(SdfFormulaType Type, string Name, string Documentation)> m_fields = [];
    private readonly List<(string Name, string Shader, string Type, string Fixed, string Hlsl, string Documentation)> m_constants = [];
    private readonly List<SdfFormulaProcedure> m_procedures = [];

    // name: the struct's name on both targets; prefix: the kernels' function prefix, a procedure's name appended
    // (sdfEdgeRoot + Start); source: what the HLSL banner says the include is generated from.
    internal SdfFormulaMachine(string name, string prefix, string source, string documentation) {
        Name = name;
        Prefix = prefix;
        Source = source;
        Documentation = documentation;
    }

    internal string Name { get; }
    internal string Prefix { get; }
    private string Source { get; }
    private string Documentation { get; }

    // A field of the state: a scalar or a condition, read and written as `state.Name`.
    internal SdfValue<T> Field<T>(string name, string documentation) where T : struct, ISdfFormulaType {
        var type = SdfValue<T>.Kind;

        if (type is not (SdfFormulaType.Scalar or SdfFormulaType.Condition)) { throw new ArgumentException($"A machine's field is a scalar or a condition; {name} is a {type}.", nameof(name)); }
        m_fields.Add((type, name, documentation));
        return new(new SdfFormulaNode(SdfFormulaOp.Name, type, FieldText(name), []));
    }

    // A single-precision constant the procedures read and both targets export: a C# const and an HLSL define.
    internal SdfValue<SdfScalar> Real(string name, string shader, double value, string documentation) {
        m_constants.Add((name, shader, "float", SdfFormula.SingleLiteral(value, shader: false), SdfFormula.SingleLiteral(value, shader: true), documentation));
        return SdfFormula.Constant(name, shader);
    }

    // An unsigned constant both targets export for their drivers (a loop's bound, a layout's word), which no procedure reads.
    internal void Count(string name, string shader, uint value, string documentation) {
        var text = value.ToString(CultureInfo.InvariantCulture) + "u";

        m_constants.Add((name, shader, "uint", text, text, documentation));
    }

    // A procedure that returns nothing, or one that returns a value of T.
    internal SdfFormulaProcedure Procedure(string name, string documentation) => Add(new SdfFormulaProcedure(this, name, result: null, documentation));
    internal SdfFormulaProcedure Procedure<T>(string name, string documentation) where T : struct, ISdfFormulaType =>
        Add(new SdfFormulaProcedure(this, name, SdfValue<T>.Kind, documentation));

    private SdfFormulaProcedure Add(SdfFormulaProcedure procedure) {
        if (m_procedures.Any(existing => existing.Name == procedure.Name)) { throw new ArgumentException($"Machine {Name} declares procedure {procedure.Name} twice.", nameof(procedure)); }
        m_procedures.Add(procedure);
        return procedure;
    }

    // A condition's literal, which both targets spell alike.
    internal static SdfValue<SdfCondition> Truth(bool value) => new(new SdfFormulaNode(SdfFormulaOp.Name, SdfFormulaType.Condition, value ? "true" : "false", []));

    internal static string FieldText(string name) => "state." + name;

    // Whether a node names a field of this machine of its own type.
    internal bool Declares(SdfFormulaNode node) =>
        (node.Op == SdfFormulaOp.Name) && m_fields.Any(field => (FieldText(field.Name) == node.Text) && (field.Type == node.Type));

    // The host's reader: the constants, fields and procedures of the struct the generator completes, and the method the
    // shader generator lowers the kernels' reader through. definition names the static field of SdfFieldFormulas that
    // holds this machine.
    internal string EmitCSharp(string @namespace, string definition) {
        var source = new StringBuilder("// <auto-generated/>\nusing System;\n\nnamespace ").Append(@namespace).Append(";\n\n");

        source.Append("partial struct ").Append(Name).Append(" {\n");
        foreach (var constant in m_constants) {
            source.Append("    /// <summary>").Append(constant.Documentation).Append("</summary>\n");
            source.Append("    public const ").Append(constant.Type).Append(' ').Append(constant.Name).Append(" = ").Append(constant.Fixed).Append(";\n");
        }
        foreach (var (type, name, documentation) in m_fields) {
            source.Append("    // ").Append(documentation).Append('\n');
            source.Append("    internal ").Append(SdfFormula.SingleTypeName(type, shader: false)).Append(' ').Append(name).Append(";\n");
        }
        foreach (var procedure in m_procedures) {
            source.Append('\n').Append(procedure.Emit(shader: false));
        }
        source.Append("\n    /// <summary>Returns the kernels' reader of this machine: the HLSL include that declares its state, its constants\n");
        source.Append("    /// and its procedures, lowered from the definition this struct's procedures are lowered from.</summary>\n");
        source.Append("    /// <returns>The include's text, with LF line endings.</returns>\n");
        source.Append("    public static string GenerateHlsl() => global::Puck.SignedDistance.SdfFieldFormulas.").Append(definition).Append(".EmitHlsl();\n");
        return source.Append("}\n").ToString();
    }

    // The kernels' reader: one include, guarded by the struct's name.
    internal string EmitHlsl() {
        var guard = string.Concat(Name.Select((character, index) => (char.IsUpper(character) && (index > 0)) ? "_" + character : char.ToUpperInvariant(character).ToString())) + "_HLSLI";
        var source = new StringBuilder("// Generated by `puck shaders generate` from ").Append(Source).Append("; regenerate it, never edit it.\n");

        source.Append("#ifndef ").Append(guard).Append("\n#define ").Append(guard).Append("\n\n");
        foreach (var constant in m_constants) {
            source.Append("// ").Append(constant.Documentation).Append('\n');
            source.Append("#define ").Append(constant.Shader).Append(' ').Append(constant.Hlsl).Append('\n');
        }
        source.Append("\n// ").Append(Documentation).Append("\nstruct ").Append(Name).Append(" {\n");
        foreach (var (type, name, documentation) in m_fields) {
            source.Append("    // ").Append(documentation).Append('\n');
            source.Append("    ").Append(SdfFormula.SingleTypeName(type, shader: true)).Append(' ').Append(name).Append(";\n");
        }
        source.Append("};\n");
        foreach (var procedure in m_procedures) {
            source.Append('\n').Append(procedure.Emit(shader: true));
        }
        return source.Append("\n#endif\n").ToString();
    }
}

// One procedure of a machine: its parameters and its steps, in order.
internal sealed class SdfFormulaProcedure {
    private readonly SdfFormulaMachine m_machine;
    private readonly List<(SdfFormulaType Type, string Name)> m_parameters = [];
    private readonly List<Step> m_steps = [];
    private SdfFormulaNode? m_return;

    // A step binds Name, or sets Field (under When, if it names one).
    private sealed record Step(string? Name, string? Field, SdfFormulaNode Value, SdfFormulaNode? When);

    internal SdfFormulaProcedure(SdfFormulaMachine machine, string name, SdfFormulaType? result, string documentation) {
        m_machine = machine;
        Name = name;
        Result = result;
        Documentation = documentation;
    }

    internal string Name { get; }
    private SdfFormulaType? Result { get; }
    private string Documentation { get; }

    internal SdfValue<T> ParameterOf<T>(string name) where T : struct, ISdfFormulaType {
        if (m_steps.Count > 0) { throw new InvalidOperationException($"Procedure {Name} declares parameter {name} after a step."); }
        m_parameters.Add((SdfValue<T>.Kind, name));
        return new(new SdfFormulaNode(SdfFormulaOp.Name, SdfValue<T>.Kind, name, []));
    }

    internal SdfValue<T> Bind<T>(string name, SdfValue<T> value) where T : struct, ISdfFormulaType {
        Append(new Step(name, null, value.Node, null));
        return new(new SdfFormulaNode(SdfFormulaOp.Name, SdfValue<T>.Kind, name, []));
    }

    internal void Set<T>(SdfValue<T> field, SdfValue<T> value, SdfValue<SdfCondition>? when = null) where T : struct, ISdfFormulaType {
        if (!m_machine.Declares(field.Node)) { throw new ArgumentException($"Procedure {Name} sets {field.Node.Text}, which is no field of machine {m_machine.Name}.", nameof(field)); }
        Append(new Step(null, field.Node.Text, value.Node, when?.Node));
    }

    internal void Return<T>(SdfValue<T> value) where T : struct, ISdfFormulaType {
        if (Result != SdfValue<T>.Kind) { throw new ArgumentException($"Procedure {Name} returns {Result?.ToString() ?? "nothing"}, not a {SdfValue<T>.Kind}.", nameof(value)); }
        if (m_return is not null) { throw new InvalidOperationException($"Procedure {Name} returns twice."); }
        m_return = value.Node;
    }

    private void Append(Step step) {
        if (m_return is not null) { throw new InvalidOperationException($"Procedure {Name} takes a step after its return."); }
        m_steps.Add(step);
    }

    // One target's procedure: a static method of the struct on the host, a function named by the machine's prefix in the
    // kernels. A scalar a kernel sets or returns is a precise float, as every bound scalar is.
    internal string Emit(bool shader) {
        if ((Result is not null) && (m_return is null)) { throw new InvalidOperationException($"Procedure {Name} returns a {Result} but names no value."); }

        var indent = shader ? "" : "    ";
        var source = new StringBuilder();
        var result = (Result is { } type) ? SdfFormula.SingleTypeName(type, shader) : "void";
        var name = shader ? m_machine.Prefix + Name : Name;
        var parameters = new[] { (shader ? "inout " : "ref ") + m_machine.Name + " state" }
            .Concat(m_parameters.Select(parameter => SdfFormula.SingleTypeName(parameter.Type, shader) + " " + parameter.Name));

        source.Append(indent).Append(shader ? "// " : "/// <summary>").Append(Documentation).Append(shader ? "\n" : "</summary>\n");
        source.Append(indent).Append(shader ? ((Result == SdfFormulaType.Scalar) ? "precise " : "") : "internal static ")
            .Append(result).Append(' ').Append(name).Append('(').Append(string.Join(", ", parameters)).Append(") {\n");
        foreach (var step in m_steps) {
            var value = SdfFormula.RenderSingle(step.Value, shader);

            source.Append(indent).Append("    ");
            if (step.Name is { } bound) {
                if (shader && (step.Value.Type == SdfFormulaType.Scalar)) { source.Append("precise "); }
                source.Append(SdfFormula.SingleTypeName(step.Value.Type, shader)).Append(' ').Append(bound).Append(" = ").Append(value).Append(";\n");
                continue;
            }
            if (step.When is { } when) { source.Append("if (").Append(SdfFormula.RenderSingle(when, shader)).Append(") "); }
            // A kernel sets a computed scalar through a precise local, so nothing contracts the arithmetic that made it.
            var computed = shader && (step.Value.Type == SdfFormulaType.Scalar) && (step.Value.Op is not (SdfFormulaOp.Name or SdfFormulaOp.Literal or SdfFormulaOp.Constant));

            source.Append(computed
                ? $"{{ precise float computed = {value}; {step.Field} = computed; }}\n"
                : (step.When is null) ? $"{step.Field} = {value};\n" : $"{{ {step.Field} = {value}; }}\n");
        }
        if (m_return is { } returned) { source.Append(indent).Append("    return ").Append(SdfFormula.RenderSingle(returned, shader)).Append(";\n"); }
        return source.Append(indent).Append("}\n").ToString();
    }
}
