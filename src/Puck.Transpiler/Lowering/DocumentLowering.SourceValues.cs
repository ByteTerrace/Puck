using System.Text.Json.Nodes;
using Puck.Transpiler.Ast;

namespace Puck.Transpiler.Lowering;

public static partial class DocumentLowering {
    internal sealed record ValueLocation(string Pointer, int IndexOffset);

    // The member pointer the values being lowered map to the text that wrote them under, when they do.
    private static readonly DocumentAnnotation<ValueLocation> ValueLocationAnnotation = DocumentAnnotation<ValueLocation>.Context(name: "DocumentValuePointer",
        digest: static location => DocumentCatalogDigests.Texts(texts: [location.Pointer, location.IndexOffset.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)]));

    // Whether lowering in `scope` maps the values it builds to the text that wrote them, under a member's pointer.
    internal static bool HasValueLocation(DocumentScope scope) => (ValueLocationAnnotation.Read(scope: scope) is not null);
    // Lowers with no value location until disposed: an expression that is not the text written at the member it fills
    // (a function's body, a binding's own expression) maps nothing under that member.
    internal static DocumentAnnotation<ValueLocation>.Holding ClearValueLocation(DocumentScope scope) =>
        (HasValueLocation(scope: scope) ? ValueLocationAnnotation.Hold(scope: scope, value: null) : default);
    private static string? ValueChild(DocumentScope scope, string member) =>
        ((ValueLocationAnnotation.Read(scope: scope) is { } location)
            ? Puck.Assets.Documents.DocumentJsonPointer.Child(name: member, pointer: location.Pointer)
            : null);
    private static T AtValuePointer<TState, T>(DocumentScope scope, string? pointer, TState state, Func<TState, T> lower, int indexOffset = 0) {
        if (pointer is null) { return lower(arg: state); }
        using var held = ValueLocationAnnotation.Hold(scope: scope, value: new ValueLocation(IndexOffset: indexOffset, Pointer: pointer));

        return lower(arg: state);
    }
    // An array element lowered at its index: under a value location, mapped to the text that wrote it and lowered with
    // its own pointer as the location; elsewhere lowered as it stands, naming no pointer.
    private static JsonNode? LowerElement(ExpressionNode element, DocumentScope scope, string? fieldKey, int index) {
        if (ValueLocationAnnotation.Read(scope: scope) is not { } location) {
            return LowerValue(expr: element, fieldKey: fieldKey, scope: scope);
        }
        var pointer = Puck.Assets.Documents.DocumentJsonPointer.Child(index: (index + location.IndexOffset), pointer: location.Pointer);

        scope.SourceMap?.RegisterValue(jsonPointer: pointer, span: element.Span, form: DocumentValueForm.Unclassified);
        using var held = ValueLocationAnnotation.Hold(scope: scope, value: new ValueLocation(IndexOffset: 0, Pointer: pointer));

        return LowerValue(expr: element, fieldKey: fieldKey, scope: scope);
    }
}
