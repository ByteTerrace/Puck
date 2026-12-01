namespace Puck.SignedDistance;

/// <summary>How a program laid over a surface's own meets it (a view's program over every material's, <c>SdfViewShade</c>):
/// an author's choice, which the engine never makes for them.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(Puck.Abstractions.Documents.StrictEnumConverter<SdfShadeOverride>))]
public enum SdfShadeOverride {
    /// <summary>The surface's own program runs under the laid program (<see cref="SdfShadeComposition.Over"/>): each output
    /// the laid program writes replaces the same output of the surface's, and its surface phase reads what the surface's
    /// wrote as its material, so a surface keeps its pattern and takes the laid light, composition or ink.</summary>
    Wrap,
    /// <summary>The laid program alone shades every surface, over each material's own values, whatever program the
    /// material names.</summary>
    Replace,
}

/// <summary>Composes shade programs as one definition, the one implementation of a composition however it is asked for:
/// a palette row's <c>shade</c> list (the language's lowering) and a program laid over another at run time
/// (<see cref="Over"/>). Each element's outputs replace the same outputs of the elements before it, and an element's
/// surface phase reads what they wrote as its material (<c>material.*</c>, <c>surface.normal</c>); the light and compose
/// phases read the composed surface through <c>surface.albedo</c> and its siblings. The composition admits as one program,
/// with one identity and one price.</summary>
public static class SdfShadeComposition {
    /// <summary>Returns <paramref name="over"/> laid over <paramref name="under"/>: one program that runs both, each
    /// output <paramref name="over"/> writes replacing <paramref name="under"/>'s, admitted through
    /// <see cref="SdfShadeProgram.Compile"/>, which compiles each distinct composition once.</summary>
    /// <param name="under">The program laid under, a surface's own.</param>
    /// <param name="over">The program laid over it.</param>
    /// <returns>The composed program.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="SdfShadeException">The composition is refused: together the two exceed a program's
    /// registers or work.</exception>
    public static SdfShadeProgram Over(SdfShadeProgram under, SdfShadeProgram over) {
        ArgumentNullException.ThrowIfNull(argument: under);
        ArgumentNullException.ThrowIfNull(argument: over);

        var parameters = new List<SdfShadeParameter>();
        var outputs = new Dictionary<(SdfShadePhase, string), SdfShadeExpression>();

        Import(definition: under.Definition, inherited: null, outputs: outputs, parameters: parameters);
        Import(definition: over.Definition, inherited: SurfaceOutputs(outputs: outputs), outputs: outputs, parameters: parameters);

        return SdfShadeProgram.Compile(definition: Definition(name: $"{under.Name}+{over.Name}", outputs: outputs, parameters: parameters));
    }
    /// <summary>Returns a composition's definition: its parameters, and its outputs in phase then ordinal name order, the
    /// order every composition writes them in.</summary>
    /// <param name="name">The composition's author name.</param>
    /// <param name="parameters">Its parameters, in slot order.</param>
    /// <param name="outputs">Its outputs, by phase and name.</param>
    /// <returns>The definition.</returns>
    public static SdfShadeDefinition Definition(string name, IReadOnlyList<SdfShadeParameter> parameters, IReadOnlyDictionary<(SdfShadePhase, string), SdfShadeExpression> outputs) {
        ArgumentNullException.ThrowIfNull(argument: outputs);

        return new(name, parameters, outputs.OrderBy(keySelector: static p => p.Key.Item1).ThenBy(keySelector: static p => p.Key.Item2, comparer: StringComparer.Ordinal)
            .Select(selector: static p => new SdfShadeOutput(p.Key.Item1, p.Key.Item2, p.Value)).ToArray());
    }
    /// <summary>Lays an admitted program's canonical definition into a composition: each named value expands into the
    /// expression it names (shared, so the compiler still lowers it once), its parameters take the composition's next
    /// slots (<c>p</c> and the slot's ordinal), and its surface phase reads <paramref name="inherited"/> where an earlier
    /// element wrote the member it reads (<see cref="Inherited"/>).</summary>
    /// <param name="definition">The program's canonical definition.</param>
    /// <param name="inherited">The surface outputs the elements before it wrote (<see cref="SurfaceOutputs"/>), or
    /// <see langword="null"/> for the first element.</param>
    /// <param name="outputs">The composition's outputs, which the program's replace.</param>
    /// <param name="parameters">The composition's parameters, which the program's join.</param>
    /// <exception cref="SdfShadeException">The definition reads a value or a parameter it does not define.</exception>
    public static void Import(SdfShadeDefinition definition, IReadOnlyDictionary<string, SdfShadeExpression>? inherited, IDictionary<(SdfShadePhase, string), SdfShadeExpression> outputs, List<SdfShadeParameter> parameters) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: outputs);
        ArgumentNullException.ThrowIfNull(argument: parameters);

        var renamed = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
        var values = new Dictionary<(SdfShadePhase, string), SdfShadeExpression>();

        foreach (var parameter in definition.Parameters) {
            var name = $"p{parameters.Count}";

            renamed.Add(key: parameter.Name, value: name);
            parameters.Add(item: parameter with { Name = name });
        }
        foreach (var value in (definition.Values ?? [])) { values[(value.Phase, value.Name)] = Expand(expression: value.Value, phase: value.Phase); }
        foreach (var output in definition.Outputs) { outputs[(output.Phase, output.Name)] = Expand(expression: output.Value, phase: output.Phase); }

        SdfShadeExpression Expand(SdfShadeExpression expression, SdfShadePhase phase) => expression.Op switch {
            "value" => (values.GetValueOrDefault(key: (phase, (expression.Name ?? "")))
                ?? throw new SdfShadeException(code: "PUCK128", message: $"The shade value '{expression.Name}' is not defined in the {phase} phase: declare it with 'let {expression.Name} = ...' earlier in the phase, or check the spelling.")),
            "parameter" => expression with {
                Name = (renamed.GetValueOrDefault(key: (expression.Name ?? ""))
                    ?? throw new SdfShadeException(code: "PUCK128", message: $"The shade parameter '{expression.Name}' is not defined: declare it in the shade template's parameter list, or check the spelling.")),
            },
            "input" => (Inherited(inherited: inherited, name: (expression.Name ?? ""), phase: phase) ?? expression),
            _ => ((expression.Arguments is { Count: > 0 } arguments)
                ? expression with { Arguments = arguments.Select(selector: a => Expand(expression: a, phase: phase)).ToArray() } : expression),
        };
    }
    /// <summary>Returns the surface outputs a composition holds so far, by output name: what a later element's surface
    /// phase reads as its material.</summary>
    /// <param name="outputs">The composition's outputs.</param>
    /// <returns>The surface outputs.</returns>
    public static Dictionary<string, SdfShadeExpression> SurfaceOutputs(IEnumerable<KeyValuePair<(SdfShadePhase, string), SdfShadeExpression>> outputs) {
        ArgumentNullException.ThrowIfNull(argument: outputs);

        return outputs.Where(predicate: static o => (o.Key.Item1 == SdfShadePhase.Surface))
            .ToDictionary(keySelector: static o => o.Key.Item2, elementSelector: static o => o.Value, comparer: StringComparer.Ordinal);
    }
    /// <summary>Returns what a composed element's surface phase reads for a material member or the surface normal: the
    /// output an earlier element wrote, or <see langword="null"/> where none did (the material's own value), outside the
    /// surface phase, and for the first element.</summary>
    /// <param name="inherited">The surface outputs the earlier elements wrote, or <see langword="null"/>.</param>
    /// <param name="name">The stamp member read.</param>
    /// <param name="phase">The phase reading it, or <see langword="null"/> outside a phase.</param>
    /// <returns>The earlier output, or <see langword="null"/>.</returns>
    public static SdfShadeExpression? Inherited(IReadOnlyDictionary<string, SdfShadeExpression>? inherited, string name, SdfShadePhase? phase) {
        ArgumentNullException.ThrowIfNull(argument: name);

        if ((inherited is not { } prior) || (phase != SdfShadePhase.Surface)) { return null; }
        var member = (name.StartsWith(value: "material.", comparisonType: StringComparison.Ordinal) ? name["material.".Length..]
            : ((name == "surface.normal") ? "normal" : null));

        return ((member is not null) && prior.TryGetValue(key: member, value: out var written)) ? written : null;
    }
}
