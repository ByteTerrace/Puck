using System.Text.Json.Serialization.Metadata;

namespace Puck.State.Rules;

/// <summary>Where an operand is spelled, for a refusal that quotes the author's own field names: every caller is
/// refused by the same shapes under different-sounding names (<c>state</c>/<c>key</c> vs <c>comparandState</c>/
/// <c>comparandKey</c> vs <c>fromState</c>/<c>fromKey</c>), so a refusal that quoted one caller's spelling at
/// another's author would name a field they never wrote.</summary>
/// <param name="RuleName">The rule being compiled.</param>
/// <param name="Verb">The authored effect or predicate verb.</param>
/// <param name="FieldLabel">The field the operand name was spelled in.</param>
/// <param name="KeyFieldLabel">The field its key was spelled in.</param>
/// <param name="AllowText">Whether a <see cref="CellKind.Text"/> row is admissible here.</param>
/// <param name="AbsenceAnswered">Whether the read's consumer answers an absent cell (the left side of <c>??</c>, or
/// <c>isAbsent</c>), so a literal key the row does not declare compiles as a read that stays absent until a write mints
/// the cell, rather than being refused.</param>
public readonly record struct OperandSite(string RuleName, string Verb, string FieldLabel, string KeyFieldLabel, bool AllowText = false, bool AbsenceAnswered = false);
/// <summary>One family of reserved operand spellings — a document project registers one per prefix it answers, and
/// the compiler consults the registered families before its own.</summary>
public abstract class OperandFamily {
    /// <summary>Gets the spellings this family answers, as an author would read them in a refusal, for the refusal
    /// that lists every reserved channel.</summary>
    public abstract IReadOnlyList<string> Spellings { get; }

    /// <summary>Compiles an operand when this family claims its name; a name the family does not claim leaves
    /// <paramref name="fact"/> null and returns <see langword="false"/> so the next family may answer it. A claimed
    /// name that is malformed throws a <see cref="RuleException"/>.</summary>
    /// <param name="reference">The authored operand: a row name, or a reserved channel as a call.</param>
    /// <param name="cell">The authored cell key, or <see langword="null"/>.</param>
    /// <param name="site">Where the operand is spelled.</param>
    /// <param name="context">The compile context.</param>
    /// <param name="fact">The compiled operand, when claimed.</param>
    /// <returns><see langword="true"/> when this family claims the name.</returns>
    public abstract bool TryCompile(StateChannelRef reference, StateChannelRef? cell, in OperandSite site, RuleCompileContext context, out IRuleOperand? fact);
}
/// <summary>One dynamic cell-key spelling a document project answers beside the library's <c>$cell:</c> and bound
/// tokens.</summary>
public abstract class KeyFamily {
    /// <summary>Compiles a key when this family claims its spelling; a spelling the family does not claim returns
    /// <see langword="false"/>.</summary>
    /// <param name="reference">The authored key.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="verb">The authored verb, for refusal text.</param>
    /// <param name="keyFieldLabel">The field the key was spelled in, for refusal text.</param>
    /// <param name="context">The compile context.</param>
    /// <param name="cell">The compiled indirection, when claimed.</param>
    /// <returns><see langword="true"/> when this family claims the spelling.</returns>
    public abstract bool TryCompile(StateChannelRef reference, string ruleName, string verb, string keyFieldLabel, RuleCompileContext context, out CompiledCellRef cell);
}
/// <summary>One authored effect arm a document project owns: the record type and its <c>$type</c> discriminator
/// (registered onto <see cref="ActionEffect"/>'s polymorphism at serializer resolution), and its compile.</summary>
/// <remarks>Every firing is one journal scope, so an arm declares nothing about transactions or branches. An arm
/// whose work cannot be rewound declares <see cref="EffectNeeds.Irreversible"/> on the compiled effect instead, and
/// the compiler defers it to commit.</remarks>
public abstract class EffectFamily {
    /// <summary>Gets the <c>$type</c> discriminator the record is spelled under.</summary>
    public abstract string Discriminator { get; }
    /// <summary>Gets the <see cref="ActionEffect"/>-derived record type.</summary>
    public abstract Type EffectType { get; }

    /// <summary>Compiles an authored effect of <see cref="EffectType"/>.</summary>
    /// <param name="effect">The effect.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="context">The compile context.</param>
    /// <returns>The compiled effect.</returns>
    public abstract IRuleEffect Compile(ActionEffect effect, string ruleName, RuleCompileContext context);
}
/// <summary>One authored predicate arm a document project owns: the record type and its discriminator, and its
/// compile — which may refuse, for an arm that is authorable only inside another program the same JSON shape
/// serves.</summary>
public abstract class PredicateFamily {
    /// <summary>Gets the <c>$type</c> discriminator the record is spelled under.</summary>
    public abstract string Discriminator { get; }
    /// <summary>Gets the <see cref="ActionPredicate"/>-derived record type.</summary>
    public abstract Type PredicateType { get; }

    /// <summary>Compiles an authored predicate of <see cref="PredicateType"/> to one gate token.</summary>
    /// <param name="predicate">The predicate.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="context">The compile context.</param>
    /// <returns>The compiled token.</returns>
    public abstract GateToken Compile(ActionPredicate predicate, string ruleName, RuleCompileContext context);
}
/// <summary>The families a rule's names resolve through: the registered families a document project supplies,
/// consulted first, then the library's own. One instance is built per document project and shared by every context
/// it compiles with.</summary>
public sealed class RuleVocabulary {
    /// <summary>Gets the library's own vocabulary with nothing registered.</summary>
    public static RuleVocabulary Core { get; } = new(
        effects: [],
        keys: [],
        operands: [],
        predicates: []
    );
    /// <summary>Gets the registered effect arms.</summary>
    public IReadOnlyList<EffectFamily> Effects { get; }
    /// <summary>Gets the registered key families, in consultation order.</summary>
    public IReadOnlyList<KeyFamily> Keys { get; }
    /// <summary>Gets the registered operand families, in consultation order.</summary>
    public IReadOnlyList<OperandFamily> Operands { get; }
    /// <summary>Gets the registered predicate arms.</summary>
    public IReadOnlyList<PredicateFamily> Predicates { get; }
    /// <summary>Gets whether unregistered leaves may use the library's predicate meanings. A scoped host can
    /// require every leaf to be registered while still sharing the compiler's Boolean structure.</summary>
    public bool CorePredicates { get; }

    /// <summary>Initializes a vocabulary over the registered families.</summary>
    /// <param name="operands">The operand families, in the order they are consulted.</param>
    /// <param name="effects">The effect arms.</param>
    /// <param name="predicates">The predicate arms.</param>
    /// <param name="keys">The key families, in the order they are consulted.</param>
    /// <param name="corePredicates">Whether unregistered leaves may use library predicates.</param>
    public RuleVocabulary(IReadOnlyList<OperandFamily> operands, IReadOnlyList<EffectFamily> effects, IReadOnlyList<PredicateFamily> predicates, IReadOnlyList<KeyFamily> keys, bool corePredicates = true) {
        ArgumentNullException.ThrowIfNull(argument: effects);
        ArgumentNullException.ThrowIfNull(argument: keys);
        ArgumentNullException.ThrowIfNull(argument: operands);
        ArgumentNullException.ThrowIfNull(argument: predicates);

        Effects = effects;
        Keys = keys;
        Operands = operands;
        Predicates = predicates;
        CorePredicates = corePredicates;
    }

    /// <summary>Finds the effect family owning an authored effect's type.</summary>
    /// <param name="effect">The effect.</param>
    /// <returns>The family, or <see langword="null"/>.</returns>
    public EffectFamily? EffectOf(ActionEffect effect) {
        ArgumentNullException.ThrowIfNull(argument: effect);

        var type = effect.GetType();

        foreach (var family in Effects) {
            if (family.EffectType == type) {
                return family;
            }
        }

        return null;
    }
    /// <summary>Appends the registered arms to a resolved polymorphic base's derived-type list — the
    /// <see cref="JsonTypeInfo"/> modifier a document project's serializer options install so
    /// <see cref="ActionEffect"/> and <see cref="ActionPredicate"/> read and write the registered arms under their
    /// discriminators.</summary>
    /// <param name="typeInfo">The type info being resolved.</param>
    public void ExtendJson(JsonTypeInfo typeInfo) {
        ArgumentNullException.ThrowIfNull(argument: typeInfo);

        if (typeInfo.PolymorphismOptions is not { } polymorphism) {
            return;
        }
        if (typeInfo.Type == typeof(ActionEffect)) {
            foreach (var family in Effects) {
                polymorphism.DerivedTypes.Add(item: new JsonDerivedType(
                    derivedType: family.EffectType,
                    typeDiscriminator: family.Discriminator
                ));
            }
        } else if (typeInfo.Type == typeof(ActionPredicate)) {
            foreach (var family in Predicates) {
                polymorphism.DerivedTypes.Add(item: new JsonDerivedType(
                    derivedType: family.PredicateType,
                    typeDiscriminator: family.Discriminator
                ));
            }
        }
    }
    /// <summary>Finds the predicate family owning an authored predicate's type.</summary>
    /// <param name="predicate">The predicate.</param>
    /// <returns>The family, or <see langword="null"/>.</returns>
    public PredicateFamily? PredicateOf(ActionPredicate predicate) {
        ArgumentNullException.ThrowIfNull(argument: predicate);

        var type = predicate.GetType();

        foreach (var family in Predicates) {
            if (family.PredicateType == type) {
                return family;
            }
        }

        return null;
    }
}
