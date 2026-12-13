using System.Globalization;
using System.Text;

namespace Puck.SignedDistance;

// The closed expression language the field's shared formulas are written in. One formula lowers to every reader the
// field has: the fixed-point C# the query evaluator runs (Puck.Maths carriers, one rounding per carrier operation, narrow
// widening primitives where a carrier-rounded intermediate would lose the answer) and the precise HLSL the kernels run,
// then the wide, dual and affine readers below. The node set is closed on purpose: every op names its lowering on every
// target here, so a formula cannot reach a construct one reader lacks. This source is also compiled into the Roslyn generator (Puck.Analyzers), which lowers
// the C# reader at build time; Puck.Shaders.Generator lowers the HLSL reader from the same objects.
internal enum SdfFormulaType { Scalar, Vector2, Vector3, Condition, Index, Rotation }

internal interface ISdfFormulaType;
internal readonly struct SdfScalar : ISdfFormulaType;
internal readonly struct SdfVector2 : ISdfFormulaType;
internal readonly struct SdfVector3 : ISdfFormulaType;
internal readonly struct SdfCondition : ISdfFormulaType;
// An unsigned header lane (a seed, a mode, a count): passed to a primitive, never computed with.
internal readonly struct SdfIndex : ISdfFormulaType;
// A unit quaternion: a point is turned back through it, and nothing else reads it.
internal readonly struct SdfRotation : ISdfFormulaType;

internal enum SdfFormulaOp {
    Name, Literal, Constant, Add, Subtract, Multiply, Divide, Negate, X, Y, Z,
    Vector2, Vector3, Abs, Min, Max, Clamp, Lerp, Length, Dot, SegmentParameter, MinLength,
    ScaledRatio, Power, FiniteOr, Ellipse2D, Equal, Less, LessEqual, Greater, GreaterEqual, And, Select, Call,
    Round, Floor, MultiplyComponents, DivideComponents, RotateInverse, Smoothstep, Fbm3, CellDistance, Sqrt, Detach,
    SweepSearch, Sin, SinCos, Exp2, Component, WithComponent,
    // The render folds' and the lane erosion's: a base-two logarithm, one lattice of value noise at a seed triple, and a
    // jittered cell's hashed offset and turn.
    Log2, ValueNoise3, CellJitterOffset, CellJitterTumble,
    // The machine reader's conditions (SdfFormulaMachine): either, not, and whether a float is finite.
    Or, Not, Finite,
}

// An operand a catalogue formula reads from its instruction: the C# argument (a CompiledInstruction lane) and the
// HLSL argument (a data0/data1 swizzle). A null side means that reader does not take the operand; a formula that
// still reads it on that side fails to compile there.
internal readonly record struct SdfFormulaOperand<T>(string? Fixed, string? Shader) where T : struct, ISdfFormulaType;

internal interface ISdfFormulaValue {
    SdfFormulaNode Node { get; }
}

internal sealed record SdfFormulaNode(
    SdfFormulaOp Op, SdfFormulaType Type, string Text, SdfFormulaNode[] Inputs, SdfFormula? Function = null, string? Shader = null
);

internal readonly record struct SdfValue<T>(SdfFormulaNode Node) : ISdfFormulaValue where T : struct, ISdfFormulaType {
    internal static SdfFormulaType Kind { get; } = typeof(T) == typeof(SdfScalar) ? SdfFormulaType.Scalar
        : typeof(T) == typeof(SdfVector2) ? SdfFormulaType.Vector2
        : typeof(T) == typeof(SdfVector3) ? SdfFormulaType.Vector3
        : typeof(T) == typeof(SdfCondition) ? SdfFormulaType.Condition
        : typeof(T) == typeof(SdfIndex) ? SdfFormulaType.Index
        : typeof(T) == typeof(SdfRotation) ? SdfFormulaType.Rotation
        : throw new ArgumentOutOfRangeException(nameof(T));

    internal static SdfValue<T> Of(SdfFormulaOp op, params ISdfFormulaValue[] inputs) =>
        new(new SdfFormulaNode(op, Kind, "", inputs.Select(static input => input.Node).ToArray()));

    public static SdfValue<T> operator +(SdfValue<T> a, SdfValue<T> b) => Of(SdfFormulaOp.Add, a, b);
    public static SdfValue<T> operator -(SdfValue<T> a, SdfValue<T> b) => Of(SdfFormulaOp.Subtract, a, b);
    public static SdfValue<T> operator -(SdfValue<T> value) => Of(SdfFormulaOp.Negate, value);
    // Scalar arithmetic; a vector scales through SdfFieldFormulas.Scale, whose carriers both define vector * scalar.
    public static SdfValue<T> operator *(SdfValue<T> a, SdfValue<T> b) => Of(SdfFormulaOp.Multiply, a, b);
    public static SdfValue<T> operator /(SdfValue<T> a, SdfValue<T> b) => Of(SdfFormulaOp.Divide, a, b);
    public static SdfValue<SdfCondition> operator <(SdfValue<T> a, SdfValue<T> b) => SdfValue<SdfCondition>.Of(SdfFormulaOp.Less, a, b);
    public static SdfValue<SdfCondition> operator >(SdfValue<T> a, SdfValue<T> b) => SdfValue<SdfCondition>.Of(SdfFormulaOp.Greater, a, b);
    public static SdfValue<SdfCondition> operator <=(SdfValue<T> a, SdfValue<T> b) => SdfValue<SdfCondition>.Of(SdfFormulaOp.LessEqual, a, b);
    public static SdfValue<SdfCondition> operator >=(SdfValue<T> a, SdfValue<T> b) => SdfValue<SdfCondition>.Of(SdfFormulaOp.GreaterEqual, a, b);
    // Conditions only.
    public static SdfValue<T> operator &(SdfValue<T> a, SdfValue<T> b) => Of(SdfFormulaOp.And, a, b);
    // Conditions only, and only in a machine (SdfFormulaMachine): the field's readers have no lowering of either.
    public static SdfValue<T> operator |(SdfValue<T> a, SdfValue<T> b) => Of(SdfFormulaOp.Or, a, b);
    public static SdfValue<T> operator !(SdfValue<T> value) => Of(SdfFormulaOp.Not, value);
}

internal partial class SdfFormula {
    // The Q48.16 grid both readers' literals round to: C# takes the nearest raw (ties to even, as FixedQ4816.FromDouble
    // rounds), HLSL the nearest float to the same decimal.
    private const double FixedScale = 65536.0;

    private readonly List<Parameter> m_parameters = [];
    private readonly List<Step> m_steps = [];
    // Whether the formula is a render-only op's, which has no wide form (Widens).
    private bool m_renderOnly;
    // Whether the box readers call the evaluator's rule for this helper (MarkBoxRule).
    private bool m_boxRule;

    private sealed record Parameter(SdfFormulaType Type, string Name, string? Fixed, string? Shader, bool Bound);
    private sealed record Step(string? Name, SdfFormulaNode Value, SdfFormulaNode? When = null);

    protected SdfFormula(string name, SdfFormulaType result) {
        Name = name;
        Result = result;
    }

    // The HLSL function name; the C# method takes the same name with its first letter raised.
    internal string Name { get; }
    private SdfFormulaType Result { get; }

    private string NameIn(bool shader) => shader ? Name : char.ToUpperInvariant(Name[0]) + Name.Substring(1);

    internal static SdfValue<T> Reference<T>(string name) where T : struct, ISdfFormulaType =>
        new(new SdfFormulaNode(SdfFormulaOp.Name, SdfValue<T>.Kind, name, []));

    // A catalogue formula's input, bound to an instruction operand.
    internal SdfValue<T> Input<T>(string name, SdfFormulaOperand<T> operand) where T : struct, ISdfFormulaType {
        m_parameters.Add(new Parameter(SdfValue<T>.Kind, name, operand.Fixed, operand.Shader, Bound: true));
        return Reference<T>(name);
    }

    // A helper formula's parameter, passed by its caller.
    internal SdfValue<T> ParameterOf<T>(string name) where T : struct, ISdfFormulaType {
        m_parameters.Add(new Parameter(SdfValue<T>.Kind, name, name, name, Bound: false));
        return Reference<T>(name);
    }

    internal SdfValue<T> Bind<T>(string name, SdfValue<T> value) where T : struct, ISdfFormulaType {
        m_steps.Add(new Step(name, value.Node));
        return Reference<T>(name);
    }

    protected void AddReturn(SdfFormulaNode value, SdfFormulaNode? condition) => m_steps.Add(new Step(null, value, condition));

    private IEnumerable<SdfFormulaNode> Nodes() => m_steps.SelectMany(static step =>
        step.When is { } condition ? Descendants(condition).Concat(Descendants(step.Value)) : Descendants(step.Value));

    private static IEnumerable<SdfFormulaNode> Descendants(SdfFormulaNode node) {
        yield return node;
        foreach (var child in node.Inputs.SelectMany(Descendants)) {
            yield return child;
        }
    }

    internal IEnumerable<SdfFormula> Dependencies() => Nodes()
        .Select(static node => node.Function).OfType<SdfFormula>().Distinct();

    // The fixed-point power reads the evaluator's exact power memo and charges the caller's work counter.
    private bool UsesPower => Nodes().Any(static node => node.Op == SdfFormulaOp.Power || node.Function?.UsesPower == true);

    private IEnumerable<Parameter> Parameters(bool shader) => m_parameters.Where(parameter =>
        (shader ? parameter.Shader : parameter.Fixed) is not null);

    internal SdfFormulaType ResultType => Result;

    // The readable lowering (Typesetting/SdfFormulaTypeset.cs, which the generator does not compile) reads a formula's
    // declared inputs, in declaration order, and its steps, in evaluation order: a step with a name binds it, one with
    // a condition returns its value when the condition holds, and the last returns its value. An input one reader does
    // not take (a reciprocal only the kernels read) is that reader's form of another, not a parameter of its own.
    internal IEnumerable<(SdfFormulaType Type, string Name, bool Bound, bool EveryReader)> DeclaredInputs =>
        m_parameters.Select(static parameter => (parameter.Type, parameter.Name, parameter.Bound, (parameter.Fixed is not null) && (parameter.Shader is not null)));
    internal IEnumerable<(string? Name, SdfFormulaNode Value, SdfFormulaNode? When)> DeclaredSteps =>
        m_steps.Select(static step => (step.Name, step.Value, step.When));

    // The walk state a formula reads on the fixed-point side: its operands whose argument is one of the given names
    // rather than an instruction lane, in parameter order.
    internal IEnumerable<(string Name, string Type)> FixedState(params string[] names) => Parameters(shader: false)
        .Where(parameter => names.Contains(parameter.Fixed!))
        .Select(static parameter => (parameter.Fixed!, TypeName(parameter.Type, shader: false)));

    // The call a catalogue dispatch makes: each operand's own argument text on that target, a walk-state operand
    // replaced by the name the calling reader holds that state under.
    internal string Dispatch(bool shader, params (string State, string Held)[] held) {
        var arguments = Parameters(shader).Select(parameter => {
            var text = (shader ? parameter.Shader : parameter.Fixed)!;
            foreach (var (state, name) in held) {
                if (text == state) { return name; }
            }
            return text;
        });
        if (!shader && !Widening && UsesPower) { arguments = arguments.Concat(["ref powerWork"]); }
        return Call(NameIn(shader), arguments);
    }

    // Every formula with the helpers it calls, each once and after its dependencies.
    internal static string EmitAll(bool shader, params SdfFormula[] formulas) {
        var written = new HashSet<SdfFormula>();
        var output = new StringBuilder();
        foreach (var formula in formulas) { Write(formula); }
        return output.ToString().TrimEnd() + "\n";

        void Write(SdfFormula formula) {
            if (!written.Add(formula)) { return; }
            foreach (var dependency in formula.Dependencies()) { Write(dependency); }
            output.Append(formula.Emit(shader)).Append('\n');
        }
    }

    internal string Emit(bool shader) {
        var source = new StringBuilder();
        var arguments = Parameters(shader).Select(parameter => TypeName(parameter.Type, shader) + " " + parameter.Name);
        if (!shader && UsesPower) { arguments = arguments.Concat(["ref PowerWork powerWork"]); }
        var prefix = shader ? (Result == SdfFormulaType.Condition ? "" : "precise ") : "private static ";
        var indent = shader ? "" : "    ";
        source.Append(indent).Append(prefix).Append(TypeName(Result, shader)).Append(' ').Append(Call(NameIn(shader), arguments)).Append(" {\n");
        var hasMemo = false;
        foreach (var step in m_steps) {
            if (!shader && !hasMemo && Descendants(step.Value).Concat(step.When is { } when ? Descendants(when) : []).Any(static node => node.Op == SdfFormulaOp.Power)) {
                source.Append(indent).Append("    var memo = CurrentPowerMemo();\n");
                hasMemo = true;
            }
            source.Append(indent).Append("    ");
            if (step.When is { } condition) {
                source.Append("if (").Append(Render(condition, shader)).Append(") { return ");
            } else if (step.Name is { } name) {
                if (shader && step.Value.Type != SdfFormulaType.Condition) { source.Append("precise "); }
                source.Append(TypeName(step.Value.Type, shader)).Append(' ').Append(name).Append(" = ");
            } else {
                source.Append("return ");
            }
            source.Append(Render(step.Value, shader)).Append(step.When is null ? ";\n" : "; }\n");
        }
        return source.Append(indent).Append("}\n").ToString();
    }

    // === The wide reader ===============================================================================================
    // A third lowering, for presentation: the fixed-point reader's text over double-precision lanes, one lane a point
    // (SdfFieldEvaluator's Wide carriers, which name every operation as the fixed carriers do). The nodes whose lowering
    // is not that renaming say so in Render. A guarded return cannot branch per lane: each guard selects its value
    // into the lanes it holds and the formula returns once every lane is taken, so a guard on an instruction's own
    // operands, which every lane shares, still skips what it guards. A vector answer selects component by component
    // (SdfFieldEvaluator's WideSelect). A formula that answers a condition has no wide form; only material winners do,
    // and the wide reader reads distances alone.
    [ThreadStatic]
    private static bool Widening;

    internal bool Widens => (Result != SdfFormulaType.Condition) && !m_renderOnly;

    // A render-only op's formula (a render fold, a lane erosion) has no wide form: the wide reader reads contact fields,
    // where no such op stands, and refuses the render reading's ops by name.
    internal void MarkRenderOnly() => m_renderOnly = true;

    // A helper whose box readers (the interval and affine overloads) call a rule of the evaluator's own, the helper's
    // name with Box appended, in place of its lowering: a mirror fold, which reads its point once in a dot and again in
    // the difference and so widens every box carrier at each fold, where its rule takes the exact image the fold is; a
    // value of the instruction alone, which its rule takes as the point reader's own wherever its operands hold one value.
    // The rule falls back on the helper's own lowering, which both box readers still emit: the interval overload as for
    // any helper, the affine one with every operand a form where the affine library lowers it. The point readers lower
    // the helper as any other.
    internal void MarkBoxRule() => m_boxRule = true;

    private string BoxRuleName => NameIn(shader: false) + "Box";

    internal static string Widen(string text) => text
        .Replace("FixedQ4816", "Wide").Replace("FixedVector2", "Wide2").Replace("FixedVector3", "Wide3").Replace("FixedQuaternion", "WideRotation");

    internal string DispatchWide() {
        Widening = true;
        try { return Widen(Dispatch(shader: false)); } finally { Widening = false; }
    }

    internal static string EmitAllWide(params SdfFormula[] formulas) {
        var written = new HashSet<SdfFormula>();
        var output = new StringBuilder();
        foreach (var formula in formulas) { Write(formula); }
        return output.ToString().TrimEnd() + "\n";

        void Write(SdfFormula formula) {
            if (!formula.Widens || !written.Add(formula)) { return; }
            foreach (var dependency in formula.Dependencies()) { Write(dependency); }
            output.Append(formula.EmitWide()).Append('\n');
        }
    }

    private string EmitWide() {
        Widening = true;
        try {
            var source = new StringBuilder();
            var arguments = Parameters(shader: false).Select(static parameter => TypeName(parameter.Type, shader: false) + " " + parameter.Name);
            var guarded = m_steps.Any(static step => step.When is not null);
            var scalar = (Result == SdfFormulaType.Scalar);
            if (guarded && !scalar && (Result is not (SdfFormulaType.Vector2 or SdfFormulaType.Vector3))) { throw new InvalidOperationException($"Field formula {Name} guards a return that is neither a scalar nor a vector."); }
            var select = (scalar ? "Wide.Select" : "WideSelect");
            source.Append("    private static ").Append(TypeName(Result, shader: false)).Append(' ').Append(Call(NameIn(shader: false), arguments)).Append(" {\n");
            if (guarded) { source.Append("        var taken = WideMask.None;\n        var result = ").Append(scalar ? "FixedQ4816.Zero" : $"default({TypeName(Result, shader: false)})").Append(";\n"); }
            foreach (var step in m_steps) {
                var value = Render(step.Value, shader: false);
                source.Append("        ");
                if (step.When is { } condition) {
                    source.Append("{ var when = (").Append(Render(condition, shader: false)).Append(").Without(taken); if (when.Any) { result = ").Append(select).Append("(when, ")
                        .Append(value).Append(", result); taken |= when; if (taken.All) { return result; } } }\n");
                } else if (step.Name is { } name) {
                    source.Append(TypeName(step.Value.Type, shader: false)).Append(' ').Append(name).Append(" = ").Append(value).Append(";\n");
                } else {
                    source.Append(guarded ? $"return {select}(taken, result, {value});\n" : $"return {value};\n");
                }
            }
            return Widen(source.Append("    }\n").ToString());
        } finally { Widening = false; }
    }

    // === The dual reader ===============================================================================================
    // A fourth lowering, for gradients: each formula again as an overload of the same name whose walk-state inputs (the
    // point, the running and candidate distances) are duals, values carried with their derivatives along the sample's world
    // axes. It has two targets, as the plain reader does: the bake's gradient walk (SDF_FIELD_DUAL, field/sdf-dual.hlsli's
    // SdfDual carriers and sdfd functions) and the query evaluator's (Puck.Maths' FixedGradient carriers and FixedGradients'
    // functions of the same names, which the contact gradient reads in one walk). Activity is forward: a node is active when
    // it reads an active input, except where its derivative is zero everywhere it is defined (a rounding, a comparison),
    // and an active node lowers to the dual library's function of its operation while an inactive one keeps the plain
    // reader's text. A helper is emitted once for each pattern of active arguments its callers pass, as an overload. A node
    // the fixed-point target cannot differentiate, such as a power whose exponent varies, leaves the formula without a
    // fixed-point dual. Its callers take the stencil.
    private static readonly string[] DualStates = ["p", "current", "candidate", "distance", "weight"];

    // A formula whose fixed-point dual would need a node that target has no dual of.
    private sealed class DualUncovered(SdfFormulaOp op) : Exception($"Field formula operation {op} has no fixed-point dual.");

    internal static string EmitAllDual(params SdfFormula[] formulas) => EmitAllDual(covered: out _, formulas: formulas, shader: true);

    // The fixed-point duals of the formulas that have one, and which they are.
    internal static string EmitAllFixedDual(out HashSet<SdfFormula> covered, params SdfFormula[] formulas) => EmitAllDual(covered: out covered, formulas: formulas, shader: false);

    private static string EmitAllDual(bool shader, out HashSet<SdfFormula> covered, SdfFormula[] formulas) {
        var written = new HashSet<string>();
        var output = new StringBuilder();

        covered = [];
        foreach (var formula in formulas) {
            if (formula.Result == SdfFormulaType.Condition) { continue; }
            var mask = formula.Parameters(shader: shader).Select(parameter => parameter.Bound && DualStates.Contains(shader ? parameter.Shader : parameter.Fixed)).ToArray();
            if (!mask.Any(static active => active) || !formula.ResultActive(mask: mask, shader: shader)) { continue; }
            try {
                formula.EmitDual(mask: mask, output: output, shader: shader, written: written);
                _ = covered.Add(formula);
            } catch (DualUncovered) when (!shader) { }
        }
        return output.ToString().TrimEnd() + "\n";
    }

    private static bool Differentiable(SdfFormulaType type) =>
        type is SdfFormulaType.Scalar or SdfFormulaType.Vector2 or SdfFormulaType.Vector3;

    private static string DualTypeName(SdfFormulaType type, bool shader) => type switch {
        SdfFormulaType.Scalar => shader ? "SdfDual" : "FixedGradient",
        SdfFormulaType.Vector2 => shader ? "SdfDual2" : "FixedGradient2",
        SdfFormulaType.Vector3 => shader ? "SdfDual3" : "FixedGradient3",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    // A dual library function by its kernel name (sdfdAdd), on the fixed-point target FixedGradients' method of the rest
    // of that name (FixedGradients.Add).
    private static string DualFunction(string name, bool shader) => shader ? name : "FixedGradients." + name.Substring(4);

    // Which named values a pattern of active parameters makes active, step by step.
    private Dictionary<string, bool> DualNames(bool[] mask, bool shader) {
        var names = new Dictionary<string, bool>();
        var parameters = Parameters(shader: shader).ToArray();
        for (var index = 0; index < parameters.Length; index++) { names[parameters[index].Name] = mask[index] && Differentiable(parameters[index].Type); }
        foreach (var step in m_steps) {
            if (step.Name is { } name) { names[name] = Active(step.Value, names); }
        }
        return names;
    }

    private bool ResultActive(bool[] mask, bool shader) {
        var names = DualNames(mask: mask, shader: shader);
        return m_steps.Any(step => step.Name is null && Active(step.Value, names));
    }

    private static bool Active(SdfFormulaNode node, Dictionary<string, bool> names) => node.Op switch {
        SdfFormulaOp.Name => names.TryGetValue(node.Text, out var active) && active,
        // A detached value is read as a constant: its derivative is taken as zero (SdfFieldFormulas.Detach).
        SdfFormulaOp.Literal or SdfFormulaOp.Constant or SdfFormulaOp.Round or SdfFormulaOp.Floor or SdfFormulaOp.Detach => false,
        // A jittered cell's hashed offset and turn are constant within the cell, as the rounding that names it is.
        SdfFormulaOp.CellJitterOffset or SdfFormulaOp.CellJitterTumble => false,
        SdfFormulaOp.Equal or SdfFormulaOp.Less or SdfFormulaOp.LessEqual or SdfFormulaOp.Greater or SdfFormulaOp.GreaterEqual or SdfFormulaOp.And
            or SdfFormulaOp.Or or SdfFormulaOp.Not or SdfFormulaOp.Finite => false,
        // The call's arguments are named by the callee's parameters, which are the same on both targets.
        SdfFormulaOp.Call => node.Function!.ResultActive(mask: node.Inputs.Select(input => Active(input, names)).ToArray(), shader: true),
        _ => node.Inputs.Any(input => Active(input, names)),
    };

    private void EmitDual(bool[] mask, HashSet<string> written, StringBuilder output, bool shader) {
        var key = Name + "/" + string.Concat(mask.Select(static active => active ? '1' : '0'));
        if (!written.Add(key)) { return; }
        try {
            var names = DualNames(mask: mask, shader: shader);
            var body = new StringBuilder();
            var parameters = Parameters(shader: shader).ToArray();
            var arguments = parameters.Select((parameter, index) => (names[parameter.Name] ? DualTypeName(parameter.Type, shader) : TypeName(parameter.Type, shader)) + " " + parameter.Name);
            var indent = shader ? "" : "    ";
            if (!shader && UsesPower) { arguments = arguments.Concat(["ref PowerWork powerWork"]); }
            body.Append(indent).Append(shader ? "" : "private static ").Append(DualTypeName(Result, shader)).Append(' ').Append(Call(NameIn(shader), arguments)).Append(" {\n");
            if (!shader && UsesPower) { body.Append(indent).Append("    var memo = CurrentPowerMemo();\n"); }
            foreach (var step in m_steps) {
                body.Append(indent).Append("    ");
                if (step.When is { } condition) {
                    body.Append("if (").Append(DualValue(condition, names, written, output, shader)).Append(") { return ").Append(DualLift(step.Value, names, written, output, shader)).Append("; }\n");
                } else if (step.Name is { } name) {
                    var active = names[name];
                    body.Append(active ? DualTypeName(step.Value.Type, shader) : TypeName(step.Value.Type, shader)).Append(' ').Append(name).Append(" = ")
                        .Append(active ? Dual(step.Value, names, written, output, shader) : DualValue(step.Value, names, written, output, shader)).Append(";\n");
                } else {
                    body.Append("return ").Append(DualLift(step.Value, names, written, output, shader)).Append(";\n");
                }
            }
            output.Append(body.Append(indent).Append("}\n")).Append('\n');
        } catch (DualUncovered) {
            _ = written.Remove(key);
            throw;
        }
    }

    // The plain value of a node: an active node's dual value, else the plain reader's text over its inputs' values.
    // A detached value is its operand's plain reading over the plain values of what that reads, so nothing under it is
    // carried as a dual.
    private static string DualValue(SdfFormulaNode node, Dictionary<string, bool> names, HashSet<string> written, StringBuilder output, bool shader) =>
        node.Op == SdfFormulaOp.Detach
            ? (node.Inputs[0].Op == SdfFormulaOp.Name
                ? DualValue(node.Inputs[0], names, written, output, shader)
                : Render(node.Inputs[0], shader, input => DualValue(input, names, written, output, shader)))
        : Active(node, names)
            ? Dual(node, names, written, output, shader) + (shader ? ".v" : ".Value")
            : Render(node, shader, input => DualValue(input, names, written, output, shader));

    // A node as a dual whether active or not: an inactive value lifts to a constant.
    private static string DualLift(SdfFormulaNode node, Dictionary<string, bool> names, HashSet<string> written, StringBuilder output, bool shader) =>
        Active(node, names) ? Dual(node, names, written, output, shader) : $"{DualFunction("sdfdLift", shader)}({DualValue(node, names, written, output, shader)})";

    // An active node as the dual library's call; an inactive operand passes its plain value to the mixed overloads.
    private static string Dual(SdfFormulaNode node, Dictionary<string, bool> names, HashSet<string> written, StringBuilder output, bool shader) {
        string Operand(int index) => Active(node.Inputs[index], names) ? Dual(node.Inputs[index], names, written, output, shader) : DualValue(node.Inputs[index], names, written, output, shader);
        string Lifted(int index) => DualLift(node.Inputs[index], names, written, output, shader);
        string Value(int index) => DualValue(node.Inputs[index], names, written, output, shader);
        bool ActiveAt(int index) => Active(node.Inputs[index], names);
        string Constants(int from) {
            for (var index = from; index < node.Inputs.Length; index++) {
                if (ActiveAt(index)) { throw new InvalidOperationException($"Field formula operation {node.Op} has no derivative through operand {index}."); }
            }
            return string.Concat(Enumerable.Range(from, node.Inputs.Length - from).Select(index => ", " + Value(index)));
        }
        string Function(string name, params string[] operands) => DualFunction(name, shader) + "(" + string.Join(", ", operands) + ")";
        return node.Op switch {
            SdfFormulaOp.Name => node.Text,
            SdfFormulaOp.Add => Function("sdfdAdd", Operand(0), Operand(1)),
            SdfFormulaOp.Subtract => Function("sdfdSubtract", Operand(0), Operand(1)),
            SdfFormulaOp.Multiply => Function("sdfdMultiply", Operand(0), Operand(1)),
            SdfFormulaOp.Divide => Function("sdfdDivide", Operand(0), Operand(1)),
            SdfFormulaOp.MultiplyComponents => Function("sdfdMultiplyComponents", Operand(0), Operand(1)),
            SdfFormulaOp.DivideComponents => Function("sdfdDivideComponents", Operand(0), Operand(1)),
            SdfFormulaOp.Min => Function("sdfdMin", Operand(0), Operand(1)),
            SdfFormulaOp.Max => Function("sdfdMax", Operand(0), Operand(1)),
            SdfFormulaOp.Dot => Function("sdfdDot", Operand(0), Operand(1)),
            SdfFormulaOp.Negate => Function("sdfdNegate", Operand(0)),
            SdfFormulaOp.X => Function("sdfdX", Operand(0)),
            SdfFormulaOp.Y => Function("sdfdY", Operand(0)),
            SdfFormulaOp.Z => Function("sdfdZ", Operand(0)),
            SdfFormulaOp.Vector2 => Function("sdfdVec2", Lifted(0), Lifted(1)),
            SdfFormulaOp.Vector3 => Function("sdfdVec3", Lifted(0), Lifted(1), Lifted(2)),
            SdfFormulaOp.Abs => Function("sdfdAbs", Operand(0)),
            SdfFormulaOp.Length => Function("sdfdLength", Operand(0)),
            SdfFormulaOp.Clamp => (ActiveAt(1) || ActiveAt(2)) ? Function("sdfdClamp", Lifted(0), Lifted(1), Lifted(2)) : Function("sdfdClamp", Lifted(0), Value(1), Value(2)),
            SdfFormulaOp.Lerp => Function("sdfdLerp", Lifted(0), Lifted(1), Lifted(2)),
            SdfFormulaOp.SegmentParameter => ActiveAt(1) ? Function("sdfdSegmentParameter", Lifted(0), Lifted(1)) : Function("sdfdSegmentParameter", Lifted(0), Value(1)),
            SdfFormulaOp.MinLength => Function("sdfdMinLength", Lifted(0), Lifted(1)),
            // The shader's |p| · (min(r) · 1/r); the fixed carrier's widened product rounded once, with its constant slope.
            SdfFormulaOp.ScaledRatio => shader
                ? Function("sdfdMultiply", Operand(0), (ActiveAt(1) || ActiveAt(3)) ? Function("sdfdMultiply", Operand(1), Operand(3)) : $"({Value(1)} * {Value(3)})")
                : (ActiveAt(1) || ActiveAt(2)) ? throw new DualUncovered(node.Op) : $"SuperellipsoidScaledRatioGradient({Lifted(0)}, {Value(1)}, {Value(2)})",
            // The fixed carrier's power reads the evaluator's exact power memo, as the plain reader's does.
            SdfFormulaOp.Power => shader
                ? (ActiveAt(1) ? Function("sdfdPower", Lifted(0), Lifted(1)) : Function("sdfdPower", Lifted(0), Value(1)))
                : ActiveAt(1) ? throw new DualUncovered(node.Op) : $"PowerGradient(memo, {Lifted(0)}, {Value(1)}, ref powerWork)",
            SdfFormulaOp.FiniteOr => Function("sdfdFiniteOr", Lifted(0), Lifted(1)),
            SdfFormulaOp.Select => Function("sdfdSelect", Value(0), Lifted(1), Lifted(2)),
            SdfFormulaOp.Smoothstep => ActiveAt(0) || ActiveAt(1)
                ? throw new InvalidOperationException("A field formula's smoothstep edges have no derivative.")
                : Function("sdfdSmoothstep", Value(0), Value(1), Lifted(2)),
            SdfFormulaOp.RotateInverse => DualFunction("sdfdRotateInverse", shader) + "(" + Lifted(0) + Constants(1) + ")",
            // The fixed-point dual is the projection's foot normal (SdfFieldEvaluator.SdfEllipse2D's dual overload), over
            // constant semi-axes.
            SdfFormulaOp.Ellipse2D => shader
                ? "sdfEllipse2D(" + Lifted(0) + ", float2(" + Constants(1).Substring(2) + "))"
                : (ActiveAt(1) || ActiveAt(2)) ? throw new DualUncovered(node.Op) : $"SdfEllipse2D({Lifted(0)}, {Value(1)}, {Value(2)})",
            SdfFormulaOp.Fbm3 => shader
                ? "sdfFbm3(" + Lifted(0) + Constants(1) + ")"
                : (ActiveAt(1) || ActiveAt(2) || ActiveAt(3) || ActiveAt(4)) ? throw new DualUncovered(node.Op) : $"Pcg3dLatticeNoise.Fbm3(q: {Lifted(0)}, seed: {Value(1)}, octaves: ((int){Value(2)}), gain: {Value(3)}, lacunarity: {Value(4)})",
            SdfFormulaOp.CellDistance => shader
                ? "sdfCellDistance(" + Lifted(0) + Constants(1) + ")"
                : (ActiveAt(1) || ActiveAt(2) || ActiveAt(3)) ? throw new DualUncovered(node.Op) : $"SampleCells({Lifted(0)}, {Value(1)}, ((SdfCellMode){Value(2)}), {Value(3)})",
            SdfFormulaOp.SweepSearch => (shader ? "sdfSweepSearch(" : "SdfSweepSearch(") + Lifted(0) + Constants(1) + ")",
            SdfFormulaOp.Sin => Function("sdfdSin", Lifted(0)),
            SdfFormulaOp.SinCos => Function("sdfdSinCos", Lifted(0)),
            SdfFormulaOp.Exp2 => Function("sdfdExp2", Lifted(0)),
            SdfFormulaOp.Sqrt => Function("sdfdSqrt", Lifted(0)),
            // The fixed carriers hold no logarithm's slope; a formula that differentiates one leaves its fixed-point callers
            // the stencil (the log sphere reads its shell detached, so its logarithm is never active).
            SdfFormulaOp.Log2 => shader ? Function("sdfdLog2", Lifted(0)) : throw new DualUncovered(node.Op),
            // The lattice's analytic gradient (sdfValueNoise3Gradient, Pcg3dLatticeNoise's dual overload) at constant seeds.
            SdfFormulaOp.ValueNoise3 => shader
                ? $"sdfdValueNoise3({Lifted(0)}, uint3({Constants(1).Substring(2)}))"
                : $"Pcg3dLatticeNoise.ValueNoise3(q: {Lifted(0)}, seedX: {Value(1)}, seedY: {Value(2)}, seedZ: {Value(3)})",
            // The index is a header lane, never a dual.
            SdfFormulaOp.Component => Function("sdfdComponent", Lifted(0), Value(1)),
            SdfFormulaOp.WithComponent => Function("sdfdWithComponent", Lifted(0), Value(1), Lifted(2)),
            SdfFormulaOp.Call => DualCall(node, names, written, output, shader),
            _ => throw new InvalidOperationException($"Field formula operation {node.Op} has no dual lowering."),
        };
    }

    private static string DualCall(SdfFormulaNode node, Dictionary<string, bool> names, HashSet<string> written, StringBuilder output, bool shader) {
        var mask = node.Inputs.Select(input => Active(input, names)).ToArray();
        var function = node.Function!;
        function.EmitDual(mask: mask, output: output, shader: shader, written: written);
        return Call(function.NameIn(shader), node.Inputs.Select((input, index) =>
            mask[index] ? Dual(input, names, written, output, shader) : DualValue(input, names, written, output, shader))
            .Concat(!shader && function.UsesPower ? ["ref powerWork"] : []));
    }

    // === The affine reader =============================================================================================
    // A fifth lowering, for bounds over a box: each formula again as an overload of the same name whose walk-state inputs
    // (the point, the running and candidate distances) are affine forms over the box's three axes (Puck.Maths'
    // FixedAffineForm carriers and FixedAffineForms' functions, named as the dual library names its), which the query
    // evaluator's box walk reads beside its interval rules (SdfFieldEvaluator.Bounds.cs) so a box keeps the correlations an
    // interval drops: a rotated box stays rotated, a blend reads its operands' difference narrow. A node is active when it
    // reads an active input, a comparison and a rounding included, since over a box neither has one value: a comparison
    // answers a FixedAffineTruth, a selection under an unknown truth joins both arms, and a guarded return the box cannot
    // decide joins its value into the answer and walks on to the next step. A node the affine library holds no enclosure
    // of (the ellipse's root, the noises, a varying exponent, segment or smoothstep edge) leaves the formula without an
    // affine overload, and the box walk takes its interval rule there.
    private sealed class AffineUncovered(SdfFormulaOp op) : Exception($"Field formula operation {op} has no affine lowering.");

    // The affine overloads of the formulas that have one, and which they are: once over the instruction's raws (covered),
    // and once over its parameter enclosures (enclosed), the overloads both share emitted once.
    //
    // THE ENCLOSED READING. Under the render reading a lane's float may lie between two raws (the evaluator's
    // CompiledInstruction.Bounds0X and the rest), and a bound over the raws alone does not hold the field the kernels
    // draw. The enclosed overloads take every lane a formula reads as an affine form of its enclosure (fresh noise, a raw
    // wide at most) beside the walk state, so the affine library's own guarantee carries the parameters too: a form holds
    // every value of its enclosure, and every operation holds its answer at every value its operands hold. A formula that
    // reads a lane no form can hold (a rotation, a side table) or a node the library holds only over a constant (a varying
    // exponent, a ratio's radii, a smoothstep's edges) has no enclosed overload, and the box walk takes its interval rule.
    internal static string EmitAllFixedAffine(out HashSet<SdfFormula> covered, out HashSet<SdfFormula> enclosed, params SdfFormula[] formulas) {
        var written = new HashSet<string>();
        var output = new StringBuilder();

        covered = [];
        enclosed = [];
        foreach (var formula in formulas) {
            if (formula.Result == SdfFormulaType.Condition) { continue; }
            var mask = formula.Parameters(shader: false).Select(static parameter => parameter.Bound && DualStates.Contains(parameter.Fixed)).ToArray();
            if (mask.Any(static active => active)) {
                try {
                    formula.EmitAffine(mask: mask, output: output, written: written);
                    _ = covered.Add(formula);
                } catch (AffineUncovered) { }
            }
            if (formula.EnclosedMask() is { } enclosedMask && enclosedMask.Any(static active => active)) {
                try {
                    formula.EmitAffine(mask: enclosedMask, output: output, written: written);
                    _ = enclosed.Add(formula);
                } catch (AffineUncovered) { }
            }
        }
        return output.ToString().TrimEnd() + "\n";
    }

    // The walk state an enclosed overload's caller passes as forms.
    private static readonly string[] EnclosedStates = ["p", "current", "candidate", "distance", "smoothRadius", "operand"];

    // A lane's enclosure as the form an enclosed dispatch passes for it, or null for an argument that reads no lane.
    private static string? EnclosureOf(string argument) {
        const string Lane = "instruction.Data";

        return argument switch {
            "Vector(instruction)" => "Lift(box: instruction.BoundsVector)",
            "Vector1(instruction)" => "Lift(box: instruction.BoundsVector1)",
            _ when argument.StartsWith(Lane, StringComparison.Ordinal) && (argument.Length == (Lane.Length + 2)) =>
                "FixedAffineForm.FromInterval(interval: instruction.Bounds" + argument.Substring(Lane.Length) + ")",
            _ => null,
        };
    }

    // Which parameters an enclosed overload takes as forms: the walk state and every lane, or null where a parameter reads
    // the instruction in a way no form holds (a rotation, a side table), which leaves the formula no enclosed overload. A
    // literal and the integer shape and blend lanes are exact, so they stay plain.
    private bool[]? EnclosedMask() {
        var parameters = Parameters(shader: false).ToArray();
        var mask = new bool[parameters.Length];

        for (var index = 0; index < parameters.Length; index++) {
            var parameter = parameters[index];
            var argument = parameter.Fixed!;

            if (!parameter.Bound) { continue; }
            mask[index] = Differentiable(parameter.Type) && (EnclosedStates.Contains(argument) || (EnclosureOf(argument) is not null));
            if (!mask[index] && argument.Contains("instruction") && (argument is not ("instruction.Shape" or "instruction.Blend"))) { return null; }
        }
        return mask;
    }

    // The call an enclosed dispatch makes: each lane's enclosure in its raw's place, the walk state by its own name.
    internal string DispatchEnclosed() {
        var arguments = Parameters(shader: false).Select(static parameter => (parameter.Bound ? EnclosureOf(parameter.Fixed!) : null) ?? parameter.Fixed!);
        if (UsesPower) { arguments = arguments.Concat(["ref powerWork"]); }
        return Call(NameIn(shader: false), arguments);
    }

    private static string AffineTypeName(SdfFormulaType type) => type switch {
        SdfFormulaType.Scalar => "FixedAffineForm",
        SdfFormulaType.Vector2 => "FixedAffineForm2",
        SdfFormulaType.Vector3 => "FixedAffineForm3",
        SdfFormulaType.Condition => "FixedAffineTruth",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    // Which named values a pattern of active parameters makes active, step by step.
    private Dictionary<string, bool> AffineNames(bool[] mask) {
        var names = new Dictionary<string, bool>();
        var parameters = Parameters(shader: false).ToArray();
        for (var index = 0; index < parameters.Length; index++) { names[parameters[index].Name] = mask[index] && Differentiable(parameters[index].Type); }
        foreach (var step in m_steps) {
            if (step.Name is { } name) { names[name] = AffineActive(step.Value, names); }
        }
        return names;
    }

    // Every node that reads an active input is active, a call included: its callee is emitted for the pattern its
    // arguments pass, and lifts whatever it returns that the pattern leaves plain.
    private static bool AffineActive(SdfFormulaNode node, Dictionary<string, bool> names) => node.Op switch {
        SdfFormulaOp.Name => names.TryGetValue(node.Text, out var active) && active,
        SdfFormulaOp.Literal or SdfFormulaOp.Constant => false,
        _ => (node.Type != SdfFormulaType.Index) && node.Inputs.Any(input => AffineActive(input, names)),
    };

    private void EmitAffine(bool[] mask, HashSet<string> written, StringBuilder output) {
        var key = Name + "/" + string.Concat(mask.Select(static active => active ? '1' : '0'));
        if (!written.Add(key)) { return; }
        try {
            var names = AffineNames(mask: mask);
            var body = new StringBuilder();
            var parameters = Parameters(shader: false).ToArray();
            var arguments = parameters.Select(parameter => (names[parameter.Name] ? AffineTypeName(parameter.Type) : TypeName(parameter.Type, shader: false)) + " " + parameter.Name);
            if (UsesPower) { arguments = arguments.Concat(["ref PowerWork powerWork"]); }
            var guarded = m_steps.Any(static step => step.When is not null);
            body.Append("    private static ").Append(AffineTypeName(Result)).Append(' ').Append(Call(NameIn(shader: false), arguments)).Append(" {\n");
            // An inactive power still reads the evaluator's exact power memo, as the plain reader's does.
            if (m_steps.Any(step => Descendants(step.Value).Concat(step.When is { } when ? Descendants(when) : []).Any(node => node.Op == SdfFormulaOp.Power && !AffineActive(node, names)))) {
                body.Append("        var memo = CurrentPowerMemo();\n");
            }
            if (guarded) { body.Append("        ").Append(AffineTypeName(Result)).Append(" affinePending = default;\n        var affineJoined = false;\n"); }
            foreach (var step in m_steps) {
                body.Append("        ");
                if (step.When is { } condition) {
                    body.Append("{ var affineWhen = ").Append(AffineTruth(condition, names, written, output))
                        .Append("; if (affineWhen != FixedAffineTruth.False) { var affineValue = ").Append(AffineLift(step.Value, names, written, output))
                        .Append("; if (affineWhen == FixedAffineTruth.True) { return (affineJoined ? FixedAffineForms.Join(affinePending, affineValue) : affineValue); } ")
                        .Append("affinePending = (affineJoined ? FixedAffineForms.Join(affinePending, affineValue) : affineValue); affineJoined = true; } }\n");
                } else if (step.Name is { } name) {
                    var active = names[name];
                    body.Append(active ? AffineTypeName(step.Value.Type) : TypeName(step.Value.Type, shader: false)).Append(' ').Append(name).Append(" = ")
                        .Append(active ? Affine(step.Value, names, written, output) : AffineValue(step.Value, names, written, output)).Append(";\n");
                } else if (guarded) {
                    body.Append("{ var affineValue = ").Append(AffineLift(step.Value, names, written, output)).Append("; return (affineJoined ? FixedAffineForms.Join(affinePending, affineValue) : affineValue); }\n");
                } else {
                    body.Append("return ").Append(AffineLift(step.Value, names, written, output)).Append(";\n");
                }
            }
            output.Append(body.Append("    }\n")).Append('\n');
        } catch (AffineUncovered) {
            _ = written.Remove(key);
            throw;
        }
    }

    // An inactive node's plain value, the plain reader's text over its inputs' plain values.
    private static string AffineValue(SdfFormulaNode node, Dictionary<string, bool> names, HashSet<string> written, StringBuilder output) =>
        AffineActive(node, names)
            ? throw new InvalidOperationException($"Field formula operation {node.Op} is active and has no plain value over a box.")
            : Render(node, shader: false, input => AffineValue(input, names, written, output));

    // A node as an affine value whether active or not: an inactive value lifts to a form holding it alone.
    private static string AffineLift(SdfFormulaNode node, Dictionary<string, bool> names, HashSet<string> written, StringBuilder output) =>
        AffineActive(node, names) ? Affine(node, names, written, output) : $"FixedAffineForms.Lift({AffineValue(node, names, written, output)})";

    // An operand as the mixed overloads take it: an active node's form, an inactive one's plain value.
    private static string AffineOperand(SdfFormulaNode node, Dictionary<string, bool> names, HashSet<string> written, StringBuilder output) =>
        AffineActive(node, names) ? Affine(node, names, written, output) : AffineValue(node, names, written, output);

    // A condition as a truth over the box; an inactive one is decided, as the plain reader decides it.
    private static string AffineTruth(SdfFormulaNode node, Dictionary<string, bool> names, HashSet<string> written, StringBuilder output) {
        if (!AffineActive(node, names)) { return $"FixedAffineForms.Truth({AffineValue(node, names, written, output)})"; }
        string Compare(string name) => $"FixedAffineForms.{name}({AffineOperand(node.Inputs[0], names, written, output)}, {AffineOperand(node.Inputs[1], names, written, output)})";
        return node.Op switch {
            SdfFormulaOp.Name => node.Text,
            SdfFormulaOp.Less => Compare("Less"),
            SdfFormulaOp.LessEqual => Compare("LessEqual"),
            SdfFormulaOp.Greater => Compare("Greater"),
            SdfFormulaOp.GreaterEqual => Compare("GreaterEqual"),
            SdfFormulaOp.Equal => Compare("Equal"),
            SdfFormulaOp.And => $"FixedAffineForms.And({AffineTruth(node.Inputs[0], names, written, output)}, {AffineTruth(node.Inputs[1], names, written, output)})",
            _ => throw new InvalidOperationException($"Field formula operation {node.Op} is no condition."),
        };
    }

    // An active node as the affine library's call.
    private static string Affine(SdfFormulaNode node, Dictionary<string, bool> names, HashSet<string> written, StringBuilder output) {
        if (node.Type == SdfFormulaType.Condition) { return AffineTruth(node, names, written, output); }
        string Operand(int index) => AffineOperand(node.Inputs[index], names, written, output);
        string Lifted(int index) => AffineLift(node.Inputs[index], names, written, output);
        string Value(int index) => AffineValue(node.Inputs[index], names, written, output);
        bool ActiveAt(int index) => AffineActive(node.Inputs[index], names);
        string Function(string name, params string[] operands) => "FixedAffineForms." + name + "(" + string.Join(", ", operands) + ")";
        string Covered(bool covered, Func<string> render) => covered ? render() : throw new AffineUncovered(node.Op);
        return node.Op switch {
            SdfFormulaOp.Name => node.Text,
            SdfFormulaOp.Add => Function("Add", Operand(0), Operand(1)),
            SdfFormulaOp.Subtract => Function("Subtract", Operand(0), Operand(1)),
            SdfFormulaOp.Multiply => Function("Multiply", Operand(0), Operand(1)),
            SdfFormulaOp.Divide => Function("Divide", Operand(0), Operand(1)),
            SdfFormulaOp.MultiplyComponents => Function("MultiplyComponents", Operand(0), Operand(1)),
            SdfFormulaOp.DivideComponents => Function("DivideComponents", Operand(0), Operand(1)),
            SdfFormulaOp.Min => Function("Min", Operand(0), Operand(1)),
            SdfFormulaOp.Max => Function("Max", Operand(0), Operand(1)),
            SdfFormulaOp.Dot => Function("Dot", Operand(0), Operand(1)),
            SdfFormulaOp.Negate => Function("Negate", Operand(0)),
            SdfFormulaOp.X => Function("X", Operand(0)),
            SdfFormulaOp.Y => Function("Y", Operand(0)),
            SdfFormulaOp.Z => Function("Z", Operand(0)),
            SdfFormulaOp.Abs => Function("Abs", Operand(0)),
            SdfFormulaOp.Length => Function("Length", Operand(0)),
            SdfFormulaOp.Round => Function("Round", Operand(0)),
            SdfFormulaOp.Floor => Function("Floor", Operand(0)),
            SdfFormulaOp.Vector2 => Function("Vec2", Lifted(0), Lifted(1)),
            SdfFormulaOp.Vector3 => Function("Vec3", Lifted(0), Lifted(1), Lifted(2)),
            SdfFormulaOp.Clamp => (ActiveAt(1) || ActiveAt(2)) ? Function("Clamp", Lifted(0), Lifted(1), Lifted(2)) : Function("Clamp", Lifted(0), Value(1), Value(2)),
            SdfFormulaOp.Lerp => Function("Lerp", Lifted(0), Lifted(1), Lifted(2)),
            SdfFormulaOp.SegmentParameter => ActiveAt(1) ? Function("SegmentParameter", Lifted(0), Lifted(1)) : Function("SegmentParameter", Lifted(0), Value(1)),
            SdfFormulaOp.MinLength => Function("MinLength", Lifted(0), Lifted(1)),
            // |p| · min(r) / r rounded once, as the fixed carrier's SuperellipsoidScaledRatio does.
            SdfFormulaOp.ScaledRatio => Covered(!ActiveAt(1) && !ActiveAt(2), () => Function("MultiplyDivide", Lifted(0), Value(1), Value(2))),
            SdfFormulaOp.Power => Covered(!ActiveAt(1), () => Function("Power", Lifted(0), Value(1))),
            SdfFormulaOp.FiniteOr => Function("FiniteOr", Lifted(0), Lifted(1)),
            SdfFormulaOp.Select => Function("Select", AffineTruth(node.Inputs[0], names, written, output), Lifted(1), Lifted(2)),
            SdfFormulaOp.Smoothstep => Covered(!ActiveAt(0) && !ActiveAt(1), () => Function("Smoothstep", Value(0), Value(1), Lifted(2))),
            SdfFormulaOp.RotateInverse => Covered(!ActiveAt(1), () => Function("RotateInverse", Lifted(0), Value(1))),
            // Detaching drops a value's derivative, never its enclosure: the bounds reader carries the operand's form.
            SdfFormulaOp.Detach => Lifted(0),
            SdfFormulaOp.Sqrt => Function("Sqrt", Lifted(0)),
            // An axis a header lane names picks or replaces one form exactly, so a warp that reads its coordinates by
            // axis (a shear) keeps the box's symbols through it.
            SdfFormulaOp.Component => Function("Component", Lifted(0), Value(1)),
            SdfFormulaOp.WithComponent => Function("WithComponent", Lifted(0), Value(1), Lifted(2)),
            // The warps' trigonometry and exponential have no enclosure in the affine library; their ops keep the box
            // walk's interval rules (the interval lowering below, RenderWarpBounds). The render folds' logarithm, the
            // lane erosion's noise and a jittered cell's hashes have none either; their ops keep the box walk's render
            // rules (SdfFieldEvaluator.RenderWarpBounds, LaneErodeBounds).
            SdfFormulaOp.Ellipse2D or SdfFormulaOp.Fbm3 or SdfFormulaOp.CellDistance or SdfFormulaOp.SweepSearch
                or SdfFormulaOp.Sin or SdfFormulaOp.SinCos or SdfFormulaOp.Exp2
                or SdfFormulaOp.Log2 or SdfFormulaOp.ValueNoise3 or SdfFormulaOp.CellJitterOffset or SdfFormulaOp.CellJitterTumble => throw new AffineUncovered(node.Op),
            SdfFormulaOp.Call => AffineCall(node, names, written, output),
            _ => throw new InvalidOperationException($"Field formula operation {node.Op} has no affine lowering."),
        };
    }

    private static string AffineCall(SdfFormulaNode node, Dictionary<string, bool> names, HashSet<string> written, StringBuilder output) {
        var mask = node.Inputs.Select(input => AffineActive(input, names)).ToArray();
        var function = node.Function!;
        if (function.m_boxRule) {
            // The rule takes every operand as a form, a plain one lifting to the form that holds it alone, and falls back
            // on the lowering with every operand a form, where the library lowers it at all.
            try {
                function.EmitAffine(mask: function.Parameters(shader: false).Select(static parameter => Differentiable(parameter.Type)).ToArray(), output: output, written: written);
            } catch (AffineUncovered) { }
        } else {
            function.EmitAffine(mask: mask, output: output, written: written);
        }
        return Call(function.m_boxRule ? function.BoxRuleName : function.NameIn(shader: false), node.Inputs.Select((input, index) =>
            mask[index] ? Affine(input, names, written, output) : AffineValue(input, names, written, output))
            .Concat(function.UsesPower ? ["ref powerWork"] : []));
    }

    // === The interval reader ===========================================================================================
    // A sixth lowering, the box walk's interval rules: each formula again as an overload of the same name over the
    // interval carriers, every scalar it reads an interval (the walk state and each lane's enclosure), every two- or
    // three-vector a vector of intervals (SdfFieldEvaluator's IntervalVector2 and IntervalVector3), a header lane the
    // index it is, and every step one carrier operation rounded outward (Puck.Maths' FixedInterval), so its answer holds
    // the fixed-point reader's at every point of its operands' intervals, and a bounded answer proves no step of that
    // reader leaves the carrier. A comparison answers a FixedAffineTruth; a selection the intervals cannot decide joins
    // both values, and a guarded return joins its value into the answer and walks on to the next step. A comparison of a
    // computed value the intervals cannot bound makes the whole answer unbounded, since the point reader may have compared
    // a wrapped value; a comparison of the formula's own inputs, which every reader reads as they are, leaves its truth
    // unknown and no more. A formula reaching a node the lowering has no rule for (a rotation, a power, a noise, the
    // ellipse's root, an exponential, a search) has no interval overload, and its entry keeps a rule of its own.
    private sealed class IntervalUncovered(SdfFormulaOp op) : Exception($"Field formula operation {op} has no interval lowering.");

    internal static string EmitAllFixedInterval(out HashSet<SdfFormula> covered, params SdfFormula[] formulas) {
        var written = new HashSet<string>();
        var output = new StringBuilder();

        covered = [];
        foreach (var formula in formulas) {
            if (formula.Result is not (SdfFormulaType.Scalar or SdfFormulaType.Vector3)) { continue; }
            try {
                formula.EmitInterval(output: output, written: written);
                _ = covered.Add(formula);
            } catch (IntervalUncovered) { }
        }
        return output.ToString().TrimEnd() + "\n";
    }

    // The interval carrier of a value of each type: a header lane stays the index it is.
    private static string IntervalTypeName(SdfFormulaType type, SdfFormulaOp op) => type switch {
        SdfFormulaType.Scalar => "FixedInterval",
        SdfFormulaType.Vector2 => "IntervalVector2",
        SdfFormulaType.Vector3 => "IntervalVector3",
        SdfFormulaType.Index => "uint",
        _ => throw new IntervalUncovered(op),
    };

    private void EmitInterval(StringBuilder output, HashSet<string> written) {
        if (!written.Add(Name + "/interval")) { return; }
        try {
            var parameters = Parameters(shader: false).ToArray();
            if (UsesPower) { throw new IntervalUncovered(SdfFormulaOp.Power); }
            var guarded = m_steps.Any(static step => step.When is not null);
            var compares = (guarded || m_steps.Any(static step => Descendants(step.Value).Any(static node => node.Op == SdfFormulaOp.Select)));
            var inputs = new HashSet<string>(parameters.Select(static parameter => parameter.Name));
            var result = IntervalTypeName(Result, SdfFormulaOp.Name);
            string Answer(string value) => compares ? $"IntervalAnswer(value: {value}, unbounded: intervalUnbounded)" : value;
            // A guarded return joins its value into the answer on the result's own carrier, a vector component by component.
            var joined = $"(intervalJoined ? {result}.Union(intervalPending, intervalValue) : intervalValue)";
            var body = new StringBuilder();
            body.Append("    private static ").Append(result).Append(' ')
                .Append(Call(NameIn(shader: false), parameters.Select(static parameter => IntervalTypeName(parameter.Type, SdfFormulaOp.Name) + " " + parameter.Name))).Append(" {\n");
            if (compares) { body.Append("        var intervalUnbounded = false;\n"); }
            if (guarded) { body.Append("        ").Append(result).Append(" intervalPending = default;\n        var intervalJoined = false;\n"); }
            foreach (var step in m_steps) {
                body.Append("        ");
                if (step.When is { } condition) {
                    body.Append("{ var intervalWhen = ").Append(IntervalTruth(condition, inputs, written, output))
                        .Append("; if (intervalWhen != FixedAffineTruth.False) { var intervalValue = ").Append(Interval(step.Value, inputs, written, output))
                        .Append("; if (intervalWhen == FixedAffineTruth.True) { return ").Append(Answer(joined)).Append("; } ")
                        .Append("intervalPending = ").Append(joined).Append("; intervalJoined = true; } }\n");
                    if (IntervalNarrowing(condition) is { } narrowing) { body.Append("        ").Append(narrowing).Append('\n'); }
                } else if (step.Name is { } name) {
                    body.Append("var ").Append(name).Append(" = ").Append(Interval(step.Value, inputs, written, output)).Append(";\n");
                } else if (guarded) {
                    body.Append("{ var intervalValue = ").Append(Interval(step.Value, inputs, written, output)).Append("; return ")
                        .Append(Answer(joined)).Append("; }\n");
                } else {
                    body.Append("return ").Append(Answer(Interval(step.Value, inputs, written, output))).Append(";\n");
                }
            }
            output.Append(body.Append("    }\n")).Append('\n');
        } catch (IntervalUncovered) {
            _ = written.Remove(Name + "/interval");
            throw;
        }
    }

    // A node as the interval carriers' call. Every rule reads each operand once, so a value an expression repeats is a
    // binding the formula names, never an operand the lowering reads twice.
    private static string Interval(SdfFormulaNode node, HashSet<string> inputs, HashSet<string> written, StringBuilder output) {
        string At(int index) => Interval(node.Inputs[index], inputs, written, output);
        var carrier = IntervalTypeName(node.Type, node.Op);
        var scalar = (node.Type == SdfFormulaType.Scalar);
        // The carrier of an operand, for a rule the vector carriers state once per width.
        string Of(int index) => IntervalTypeName(node.Inputs[index].Type, node.Op);
        return node.Op switch {
            SdfFormulaOp.Name => node.Text,
            SdfFormulaOp.Literal or SdfFormulaOp.Constant => $"FixedInterval.FromPoint(value: {Render(node, shader: false)})",
            // The vector carriers define these componentwise, and a vector times or over a scalar scales each component.
            SdfFormulaOp.Add => $"({At(0)} + {At(1)})",
            SdfFormulaOp.Subtract => $"({At(0)} - {At(1)})",
            SdfFormulaOp.Multiply => $"({At(0)} * {At(1)})",
            SdfFormulaOp.Divide => $"({At(0)} / {At(1)})",
            SdfFormulaOp.Negate => $"(-{At(0)})",
            SdfFormulaOp.X => $"{At(0)}.X",
            SdfFormulaOp.Y => $"{At(0)}.Y",
            SdfFormulaOp.Z => $"{At(0)}.Z",
            SdfFormulaOp.Vector2 => $"new IntervalVector2(X: {At(0)}, Y: {At(1)})",
            SdfFormulaOp.Vector3 => $"new IntervalVector3(X: {At(0)}, Y: {At(1)}, Z: {At(2)})",
            SdfFormulaOp.Abs => scalar ? $"FixedInterval.Abs(value: {At(0)})" : $"{At(0)}.Abs()",
            SdfFormulaOp.Min when scalar => $"FixedInterval.Min(first: {At(0)}, second: {At(1)})",
            SdfFormulaOp.Max when scalar => $"FixedInterval.Max(first: {At(0)}, second: {At(1)})",
            SdfFormulaOp.Clamp => $"{(scalar ? "FixedInterval" : carrier)}.Clamp(value: {At(0)}, minimum: {At(1)}, maximum: {At(2)})",
            SdfFormulaOp.Floor when scalar => $"FixedInterval.Floor(value: {At(0)})",
            SdfFormulaOp.Round => scalar ? $"FixedInterval.Round(value: {At(0)})" : $"{At(0)}.Round()",
            SdfFormulaOp.Sqrt => $"FixedInterval.Sqrt(value: {At(0)})",
            SdfFormulaOp.MultiplyComponents => $"{carrier}.MultiplyComponents(left: {At(0)}, right: {At(1)})",
            SdfFormulaOp.DivideComponents => $"{carrier}.DivideComponents(left: {At(0)}, right: {At(1)})",
            // Detaching drops a value's derivative, never its enclosure.
            SdfFormulaOp.Detach => At(0),
            // A fixed carrier saturates rather than overflowing to a float's infinity, so its fallback is never read.
            SdfFormulaOp.FiniteOr => At(0),
            // The carrier's length rounds the exact sum of squares once, which the interval's magnitude encloses.
            SdfFormulaOp.Length when node.Inputs[0].Op == SdfFormulaOp.Vector2 =>
                $"FixedInterval.Magnitude(x: {Interval(node.Inputs[0].Inputs[0], inputs, written, output)}, y: {Interval(node.Inputs[0].Inputs[1], inputs, written, output)})",
            SdfFormulaOp.Length => $"{At(0)}.Length",
            SdfFormulaOp.Dot => $"{Of(0)}.Dot(left: {At(0)}, right: {At(1)})",
            // The carriers' widening projection, its exact quotient enclosed at the extreme corners.
            SdfFormulaOp.SegmentParameter => $"{Of(0)}.SegmentParameter(point: {At(0)}, segment: {At(1)})",
            SdfFormulaOp.MinLength => $"FixedInterval.Min(first: {At(0)}.Length, second: {At(1)}.Length)",
            SdfFormulaOp.Select when scalar => $"IntervalSelect(truth: {IntervalTruth(node.Inputs[0], inputs, written, output)}, whenTrue: {At(1)}, whenFalse: {At(2)})",
            SdfFormulaOp.Sin => $"FixedInterval.Sin(angle: {At(0)})",
            SdfFormulaOp.SinCos => $"IntervalVector2.SinCos(angle: {At(0)})",
            // An axis a header lane names, read or replaced as the fixed carrier's indexer and With do.
            SdfFormulaOp.Component => $"{At(0)}[(int){At(1)}]",
            SdfFormulaOp.WithComponent => $"{At(0)}.With((int){At(1)}, {At(2)})",
            SdfFormulaOp.Call => IntervalCall(node, inputs, written, output),
            _ => throw new IntervalUncovered(node.Op),
        };
    }

    // Past a guard whose condition compares a named value with a constant, the point reader holds only the values the
    // condition refuses, so the name's interval narrows to them there: a guard that keeps a later divisor off zero keeps
    // its interval off zero too. The narrowed interval is never empty, since a guard true over all of it has returned.
    private static string? IntervalNarrowing(SdfFormulaNode condition) {
        static bool IsPoint(SdfFormulaNode node) => node.Op is SdfFormulaOp.Literal or SdfFormulaOp.Constant;
        if (condition.Op is not (SdfFormulaOp.Less or SdfFormulaOp.LessEqual or SdfFormulaOp.Greater or SdfFormulaOp.GreaterEqual)) { return null; }
        var (left, right) = (condition.Inputs[0], condition.Inputs[1]);
        // The comparison read as name OP point, its sense turned when the name stands on the right.
        var (name, point, op) = (left.Op == SdfFormulaOp.Name && IsPoint(right)) ? (left.Text, right, condition.Op)
            : (right.Op == SdfFormulaOp.Name && IsPoint(left)) ? (right.Text, left, condition.Op switch {
                SdfFormulaOp.Less => SdfFormulaOp.Greater,
                SdfFormulaOp.LessEqual => SdfFormulaOp.GreaterEqual,
                SdfFormulaOp.Greater => SdfFormulaOp.Less,
                _ => SdfFormulaOp.LessEqual,
            })
            : ((string?)null, left, condition.Op);
        if (name is null) { return null; }
        var value = Render(point, shader: false);
        // A refused name < p is at least p, a refused name ≤ p at least a raw past it, and the mirror images below.
        return op switch {
            SdfFormulaOp.Less => $"{name} = FixedInterval.Max(first: {name}, second: FixedInterval.FromPoint(value: {value}));",
            SdfFormulaOp.LessEqual => $"{name} = FixedInterval.Max(first: {name}, second: FixedInterval.FromPoint(value: ({value} + FixedQ4816.Epsilon)));",
            SdfFormulaOp.Greater => $"{name} = FixedInterval.Min(first: {name}, second: FixedInterval.FromPoint(value: {value}));",
            _ => $"{name} = FixedInterval.Min(first: {name}, second: FixedInterval.FromPoint(value: ({value} - FixedQ4816.Epsilon)));",
        };
    }

    // A condition as a truth over the intervals. A comparison of computed values marks the overload's answer unbounded
    // where either side is (SdfFieldEvaluator's IntervalLess and the rest); one of the formula's inputs and constants
    // alone only reads its truth.
    private static string IntervalTruth(SdfFormulaNode node, HashSet<string> inputs, HashSet<string> written, StringBuilder output) {
        bool Computed(SdfFormulaNode operand) => !((operand.Op is SdfFormulaOp.Literal or SdfFormulaOp.Constant) || ((operand.Op == SdfFormulaOp.Name) && inputs.Contains(operand.Text)));
        string Compare(string name, int left, int right) {
            var (first, second) = (Interval(node.Inputs[left], inputs, written, output), Interval(node.Inputs[right], inputs, written, output));
            return (Computed(node.Inputs[left]) || Computed(node.Inputs[right]))
                ? $"Interval{name}(left: {first}, right: {second}, unbounded: ref intervalUnbounded)"
                : $"FixedInterval.{name}(left: {first}, right: {second})";
        }
        return node.Op switch {
            SdfFormulaOp.Less => Compare("Less", 0, 1),
            SdfFormulaOp.LessEqual => Compare("LessEqual", 0, 1),
            SdfFormulaOp.Greater => Compare("Less", 1, 0),
            SdfFormulaOp.GreaterEqual => Compare("LessEqual", 1, 0),
            SdfFormulaOp.Equal => Compare("Equal", 0, 1),
            SdfFormulaOp.And => $"FixedAffineForms.And({IntervalTruth(node.Inputs[0], inputs, written, output)}, {IntervalTruth(node.Inputs[1], inputs, written, output)})",
            _ => throw new IntervalUncovered(node.Op),
        };
    }

    // The walk state an interval dispatch passes by its own name, every other bound input reading its lane's enclosure.
    private static readonly string[] IntervalStates = ["p", "current", "candidate", "distance", "smoothRadius", "operand", "distanceScale", "weight"];

    // The call an interval dispatch makes for a formula over its instruction: each lane's enclosure in its raw's place (a
    // vector lane's as a vector of them), a header lane as the index it is, any other argument as the point it is, the walk
    // state by its own name.
    internal string DispatchInterval() {
        const string Lane = "instruction.Data";

        return Call(NameIn(shader: false), Parameters(shader: false).Select(static parameter => parameter.Fixed! switch {
            var argument when !parameter.Bound || IntervalStates.Contains(argument) => argument,
            var argument when argument.StartsWith(Lane, StringComparison.Ordinal) && (argument.Length == (Lane.Length + 2)) => "instruction.Bounds" + argument.Substring(Lane.Length),
            "Vector(instruction)" => "instruction.BoundsVector",
            "Vector1(instruction)" => "instruction.BoundsVector1",
            var argument when parameter.Type == SdfFormulaType.Index => argument,
            var argument when parameter.Type == SdfFormulaType.Vector3 => $"IntervalVector3.FromPoint(value: {argument})",
            var argument => $"FixedInterval.FromPoint(value: {argument})",
        }));
    }

    private static string IntervalCall(SdfFormulaNode node, HashSet<string> inputs, HashSet<string> written, StringBuilder output) {
        var function = node.Function!;
        function.EmitInterval(output: output, written: written);
        return Call(function.m_boxRule ? function.BoxRuleName : function.NameIn(shader: false), node.Inputs.Select(input => Interval(input, inputs, written, output)));
    }

    protected SdfFormulaNode Invoke(params ISdfFormulaValue[] arguments) {
        if (m_parameters.Any(static parameter => parameter.Bound)
            || !m_parameters.Select(static parameter => parameter.Type).SequenceEqual(arguments.Select(static argument => argument.Node.Type))) {
            throw new ArgumentException($"Incorrect arguments for field formula {Name}.", nameof(arguments));
        }
        return new SdfFormulaNode(SdfFormulaOp.Call, Result, Name, arguments.Select(static argument => argument.Node).ToArray(), this);
    }

    private static string Call(string name, IEnumerable<string> arguments) => name + "(" + string.Join(", ", arguments) + ")";

    private static string TypeName(SdfFormulaType type, bool shader) => type switch {
        SdfFormulaType.Scalar => (shader || Single) ? "float" : "FixedQ4816",
        SdfFormulaType.Vector2 => shader ? "float2" : "FixedVector2",
        SdfFormulaType.Vector3 => shader ? "float3" : "FixedVector3",
        SdfFormulaType.Condition => Widening ? "WideMask" : "bool",
        SdfFormulaType.Index => "uint",
        SdfFormulaType.Rotation => shader ? "float4" : "FixedQuaternion",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    // inputs renders each operand; by default the same reader's text, the dual reader's plain values otherwise.
    private static string Render(SdfFormulaNode node, bool shader, Func<SdfFormulaNode, string>? inputs = null) {
        if (Single && !SingleOps.Contains(node.Op)) { throw new InvalidOperationException($"Formula operation {node.Op} has no single-precision lowering."); }
        var operand = inputs ?? (input => Render(input, shader));
        string At(int index) => operand(node.Inputs[index]);
        string Binary(string op) => $"({At(0)} {op} {At(1)})";
        string Arguments() => string.Join(", ", node.Inputs.Select(operand));
        // A scalar or vector intrinsic: HLSL's lower-case overload, MathF's for a single-precision C# scalar, or the C#
        // carrier's static method of that name.
        string Math(string name) => shader
            ? $"{name.ToLowerInvariant()}({Arguments()})"
            : Single ? $"MathF.{name}({Arguments()})"
            : $"{TypeName(node.Inputs[0].Type, shader: false)}.{name}({Arguments()})";
        string Member(string name) => At(0) + "." + (shader ? name.ToLowerInvariant() : name);
        return node.Op switch {
            SdfFormulaOp.Name => node.Text,
            SdfFormulaOp.Literal => RenderLiteral(double.Parse(node.Text, CultureInfo.InvariantCulture), shader),
            SdfFormulaOp.Constant => shader ? node.Shader! : (Widening && (node.Type == SdfFormulaType.Scalar)) ? $"((double){node.Text})" : node.Text,
            SdfFormulaOp.Add => Binary("+"),
            SdfFormulaOp.Subtract => Binary("-"),
            SdfFormulaOp.Multiply => Binary("*"),
            SdfFormulaOp.Divide => Binary("/"),
            SdfFormulaOp.Negate => $"(-{At(0)})",
            SdfFormulaOp.X => Member("X"),
            SdfFormulaOp.Y => Member("Y"),
            SdfFormulaOp.Z => Member("Z"),
            SdfFormulaOp.Vector2 or SdfFormulaOp.Vector3 => (shader ? "" : "new ") + Call(TypeName(node.Type, shader), node.Inputs.Select(operand)),
            SdfFormulaOp.Abs => Math("Abs"),
            SdfFormulaOp.Min => Math("Min"),
            SdfFormulaOp.Max => Math("Max"),
            // A single-precision clamp is HLSL's min(max(x, low), high), which never throws on crossed bounds as
            // MathF.Clamp would.
            SdfFormulaOp.Clamp => (Single && !shader) ? $"MathF.Min(MathF.Max({At(0)}, {At(1)}), {At(2)})" : Math("Clamp"),
            SdfFormulaOp.Lerp => Math("Lerp"),
            SdfFormulaOp.Dot => Math("Dot"),
            SdfFormulaOp.Length => shader ? $"length({At(0)})" : Member("Length"),
            // The carriers divide the exact dot products once (FixedVector2/3.SegmentParameter); a zero segment is its
            // origin on both.
            SdfFormulaOp.SegmentParameter => shader
                ? $"(dot({At(1)}, {At(1)}) > 0.0 ? saturate(dot({At(0)}, {At(1)}) / dot({At(1)}, {At(1)})) : 0.0)"
                : Math("SegmentParameter"),
            // The smaller of two lengths: one root of the smaller square in float, both roots taken exactly in fixed
            // point, where a squared length saturates the carrier long before its root does.
            SdfFormulaOp.MinLength => shader
                ? $"sqrt(min(dot({At(0)}, {At(0)}), dot({At(1)}, {At(1)})))"
                : $"FixedQ4816.Min({At(0)}.Length, {At(1)}.Length)",
            // |p| · min(r) / r: the fixed carrier widens the product and rounds once; the shader multiplies by the
            // packed reciprocal radius.
            SdfFormulaOp.ScaledRatio => shader
                ? $"({At(0)} * ({At(1)} * {At(3)}))"
                : $"SuperellipsoidScaledRatio({At(0)}, {At(2)}, {At(1)})",
            SdfFormulaOp.Power => shader ? $"pow({At(0)}, {At(1)})" : Widening ? $"Wide.Pow({At(0)}, {At(1)})" : $"memo.Pow({At(0)}, {At(1)}, ref powerWork)",
            // A float that overflowed to infinity or NaN takes the fallback; the fixed carrier saturates instead.
            SdfFormulaOp.FiniteOr => shader
                ? $"((asuint({At(0)}) & 0x7F800000u) == 0x7F800000u ? {At(1)} : {At(0)})"
                : At(0),
            // The ellipse's projection root is bisected by a loop the expression language does not carry, so its core
            // is a primitive of each reader: SdfFieldEvaluator.SdfEllipse2D and sdfEllipse2D (field/sdf-ellipse.hlsli).
            SdfFormulaOp.Ellipse2D => shader
                ? $"sdfEllipse2D({At(0)}, float2({At(1)}, {At(2)}))"
                : $"SdfEllipse2D({At(0)}, {At(1)}, {At(2)})",
            SdfFormulaOp.Round => Math("Round"),
            SdfFormulaOp.Floor => Math("Floor"),
            // Component by component: HLSL's operators, the fixed vector's named methods.
            SdfFormulaOp.MultiplyComponents => shader ? Binary("*") : Math("Multiply"),
            SdfFormulaOp.DivideComponents => shader ? Binary("/") : Math("Divide"),
            SdfFormulaOp.RotateInverse => shader
                ? $"rotatePointByInverseQuaternion({At(0)}, {At(1)})"
                : $"{At(1)}.RotateInverse({At(0)})",
            SdfFormulaOp.Smoothstep => shader ? $"smoothstep({Arguments()})" : $"FixedQ4816.Smoothstep({Arguments()})",
            // The noises loop over octaves and cells, which the expression language does not carry, so each is a
            // primitive of each reader: Pcg3dLatticeNoise.Fbm3 and sdfFbm3, SdfFieldEvaluator.SampleCells and
            // sdfCellDistance (field/sdf-noise.hlsli).
            SdfFormulaOp.Fbm3 => shader
                ? $"sdfFbm3({Arguments()})"
                : Widening ? $"WideFbm3({Arguments()})"
                : $"Pcg3dLatticeNoise.Fbm3(q: {At(0)}, seed: {At(1)}, octaves: ((int){At(2)}), gain: {At(3)}, lacunarity: {At(4)})",
            SdfFormulaOp.CellDistance => shader
                ? $"sdfCellDistance({Arguments()})"
                : $"SampleCells({At(0)}, {At(1)}, ((SdfCellMode){At(2)}), {At(3)})",
            SdfFormulaOp.Sqrt => Math("Sqrt"),
            SdfFormulaOp.Detach => At(0),
            // A swept strand's least gap is searched by a loop the expression language does not carry, so the search is
            // a primitive of each reader: SdfFieldEvaluator.SdfSweepSearch and sdfSweepSearch (field/sdf-shapes.hlsli).
            SdfFormulaOp.SweepSearch => shader ? $"sdfSweepSearch({Arguments()})" : $"SdfSweepSearch({Arguments()})",
            SdfFormulaOp.Sin => Math("Sin"),
            SdfFormulaOp.SinCos => shader ? $"sdfSinCos({At(0)})" : $"SdfSinCos({At(0)})",
            SdfFormulaOp.Exp2 => Math("Exp2"),
            SdfFormulaOp.Log2 => Math("Log2"),
            // One lattice of the value noise at a seed triple, a primitive of each reader as the octave sum is:
            // Pcg3dLatticeNoise.ValueNoise3 and sdfValueNoise3 (field/sdf-noise.hlsli).
            SdfFormulaOp.ValueNoise3 => shader
                ? $"sdfValueNoise3({At(0)}, uint3({At(1)}, {At(2)}, {At(3)}))"
                : $"Pcg3dLatticeNoise.ValueNoise3(q: {At(0)}, seedX: {At(1)}, seedY: {At(2)}, seedZ: {At(3)})",
            // A jittered cell's offset and turn hash its integer cell, which the expression language does not carry, so each
            // is a primitive of each reader: SdfFieldEvaluator's over SdfCellJitterMath, and sdfCellJitterOffset and
            // sdfCellJitterTumble (field/sdf-cells.hlsli).
            SdfFormulaOp.CellJitterOffset => shader ? $"sdfCellJitterOffset({Arguments()})" : $"SdfCellJitterOffset({Arguments()})",
            SdfFormulaOp.CellJitterTumble => shader ? $"sdfCellJitterTumble({Arguments()})" : $"SdfCellJitterTumble({Arguments()})",
            // A vector's component at an index a header lane holds: the kernels select it by comparison
            // (Shared/component.hlsli), the carriers index it.
            SdfFormulaOp.Component => shader ? $"puckComponent({At(0)}, {At(1)})" : $"{At(0)}[(int){At(1)}]",
            SdfFormulaOp.WithComponent => shader ? $"puckWithComponent({At(0)}, {At(1)}, {At(2)})" : $"{At(0)}.With((int){At(1)}, {At(2)})",
            SdfFormulaOp.Equal => Binary("=="),
            SdfFormulaOp.Less => Binary("<"),
            SdfFormulaOp.LessEqual => Binary("<="),
            SdfFormulaOp.Greater => Binary(">"),
            SdfFormulaOp.GreaterEqual => Binary(">="),
            SdfFormulaOp.And => Binary(Widening ? "&" : "&&"),
            SdfFormulaOp.Or => Binary("||"),
            SdfFormulaOp.Not => $"(!{At(0)})",
            // The shader tests the exponent's bits, which no fast-math setting folds away; a fixed carrier is always finite.
            SdfFormulaOp.Finite => shader
                ? $"((asuint({At(0)}) & 0x7F800000u) != 0x7F800000u)"
                : Single ? $"float.IsFinite({At(0)})" : "true",
            SdfFormulaOp.Select => Widening ? $"Wide.Select({At(0)}, {At(1)}, {At(2)})" : $"({At(0)} ? {At(1)} : {At(2)})",
            SdfFormulaOp.Call => Call(node.Function!.NameIn(shader), node.Inputs.Select(operand)
                .Concat(!shader && !Widening && node.Function!.UsesPower ? ["ref powerWork"] : [])),
            _ => throw new ArgumentOutOfRangeException(nameof(node)),
        };
    }

    private static string RenderLiteral(double value, bool shader) {
        if (Single) {
            // Both readers parse the same single's shortest round-trip text, so a literal is one float on both.
            var single = ((float)value).ToString("R", CultureInfo.InvariantCulture);
            var real = (single.IndexOf('.') >= 0 || single.IndexOf('E') >= 0) ? single : single + ".0";
            return shader ? real : real + "f";
        }
        if (shader) {
            var text = value.ToString("R", CultureInfo.InvariantCulture);
            return (text.IndexOf('.') >= 0 || text.IndexOf('E') >= 0) ? text : text + ".0";
        }
        var raw = (long)Math.Round(value * FixedScale, MidpointRounding.ToEven);
        return raw switch {
            0L => "FixedQ4816.Zero",
            (long)FixedScale => "FixedQ4816.One",
            _ => "FixedQ4816.FromRawBits(" + raw.ToString(CultureInfo.InvariantCulture) + "L)",
        };
    }

    internal static SdfValue<SdfScalar> Literal(double value) {
        if (double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) > (1L << 46)) {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A field formula literal must be finite and within the fixed-point carrier.");
        }
        return new(new SdfFormulaNode(SdfFormulaOp.Literal, SdfFormulaType.Scalar, value.ToString("R", CultureInfo.InvariantCulture), []));
    }

    // A named constant both readers already hold: its C# field and its generated HLSL define.
    internal static SdfValue<SdfScalar> Constant(string fixedName, string shaderName) =>
        new(new SdfFormulaNode(SdfFormulaOp.Constant, SdfFormulaType.Scalar, fixedName, [], Shader: shaderName));

    // A named header-lane value both readers already hold (an enumeration member, a hash stream): its C# unsigned
    // expression and its generated HLSL define. A lane is only compared or passed to a primitive, never computed with.
    internal static SdfValue<SdfIndex> IndexConstant(string fixedName, string shaderName) =>
        new(new SdfFormulaNode(SdfFormulaOp.Constant, SdfFormulaType.Index, fixedName, [], Shader: shaderName));
}

internal sealed class SdfFormula<T>(string name) : SdfFormula(name, SdfValue<T>.Kind) where T : struct, ISdfFormulaType {
    internal void Return(SdfValue<T> value) => AddReturn(value.Node, condition: null);
    internal void ReturnIf(SdfValue<SdfCondition> condition, SdfValue<T> value) => AddReturn(value.Node, condition.Node);
    internal SdfValue<T> Call(params ISdfFormulaValue[] arguments) => new(Invoke(arguments));
}
