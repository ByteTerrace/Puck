namespace Puck.State;

/// <summary>Marks a type that owns continuation sections (a body, a population slot): every instance field it declares
/// is a holder (<see cref="VersionedHolder"/>), the <see cref="SlotBinding"/> its holders note through, or carries a
/// <see cref="NotSectionAttribute"/> naming what else it is. The DOOR004 analyzer rule holds this at the declaration, so
/// a field added to an owner is either continuation behind a door or says why it is not.</summary>
[AttributeUsage(validOn: (AttributeTargets.Class | AttributeTargets.Struct), Inherited = false)]
public sealed class SectionOwnerAttribute : Attribute;
/// <summary>What a field of a section owner that is not a section is.</summary>
public enum NotSectionKind : byte {
    /// <summary>Set from the kit, the document or the population and set again after a restore: never continuation.</summary>
    Configuration,
    /// <summary>A cache of a function of continuation or configuration, taken again on demand.</summary>
    Derived,
    /// <summary>State one step or one pass writes and reads, meaningless after it ends.</summary>
    Scratch,
    /// <summary>A read-back for an operator or a counter, which no simulation reads.</summary>
    Diagnostic,
    /// <summary>The owner's place: its slot, its population, the lanes it reads, the identity it plays as.</summary>
    Binding,
    /// <summary>Continuation kept outside a holder behind a write door of its own that notes the slot (a setter, an
    /// edit property, a noting method).</summary>
    Door,
}
/// <summary>Labels a field (or an auto-property's backing field) of a <see cref="SectionOwnerAttribute"/> type that is
/// not a section: what it is, so a reader and the DOOR004 rule know it is neither hashed nor restored as state.</summary>
/// <param name="kind">What the field is.</param>
[AttributeUsage(validOn: (AttributeTargets.Field | AttributeTargets.Property), Inherited = false)]
public sealed class NotSectionAttribute(NotSectionKind kind) : Attribute {
    /// <summary>Gets what the field is.</summary>
    public NotSectionKind Kind { get; } = kind;
}
