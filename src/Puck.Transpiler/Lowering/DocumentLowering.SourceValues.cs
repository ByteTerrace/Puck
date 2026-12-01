using System.Text.Json.Nodes;
using Puck.Transpiler.Ast;

namespace Puck.Transpiler.Lowering;

public static partial class DocumentLowering {
    private const string ValuePointerKey = "DocumentValuePointer";

    private sealed record ValueLocation(string Pointer, int IndexOffset);

    // Whether lowering in `scope` maps the values it builds to the text that wrote them, under a member's pointer.
    internal static bool HasValueLocation(DocumentScope scope) => (scope.Annotations.GetValueOrDefault(key: ValuePointerKey) is ValueLocation);
    // Lowers with no value location until disposed: an expression that is not the text written at the member it fills
    // (a function's body, a binding's own expression) maps nothing under that member.
    internal static ValueLocationScope ClearValueLocation(DocumentScope scope) {
        if (scope.Annotations.GetValueOrDefault(key: ValuePointerKey) is not ValueLocation location) { return default; }
        scope.Annotations[ValuePointerKey] = null;
        return new ValueLocationScope(location: location, scope: scope);
    }
    internal readonly struct ValueLocationScope(DocumentScope? scope, object? location) : IDisposable {
        public void Dispose() {
            if (scope is not null) { scope.Annotations[ValuePointerKey] = location; }
        }
    }
    private static string? ValueChild(DocumentScope scope, string member) =>
        ((scope.Annotations.GetValueOrDefault(key: ValuePointerKey) is ValueLocation location)
            ? Puck.Assets.Documents.DocumentJsonPointer.Child(name: member, pointer: location.Pointer)
            : null);
    private static T AtValuePointer<TState, T>(DocumentScope scope, string? pointer, TState state, Func<TState, T> lower, int indexOffset = 0) {
        if (pointer is null) { return lower(arg: state); }
        var previous = scope.Annotations.GetValueOrDefault(key: ValuePointerKey);

        scope.Annotations[ValuePointerKey] = new ValueLocation(IndexOffset: indexOffset, Pointer: pointer);
        try { return lower(arg: state); } finally { scope.Annotations[ValuePointerKey] = previous; }
    }
    // An array element lowered at its index: under a value location, mapped to the text that wrote it and lowered with
    // its own pointer as the location; elsewhere lowered as it stands, naming no pointer.
    private static JsonNode? LowerElement(ExpressionNode element, DocumentScope scope, string? fieldKey, int index) {
        if (scope.Annotations.GetValueOrDefault(key: ValuePointerKey) is not ValueLocation location) {
            return LowerValue(expr: element, fieldKey: fieldKey, scope: scope);
        }
        var pointer = Puck.Assets.Documents.DocumentJsonPointer.Child(index: (index + location.IndexOffset), pointer: location.Pointer);

        scope.SourceMap?.RegisterValue(jsonPointer: pointer, span: element.Span, form: DocumentValueForm.Unclassified);
        scope.Annotations[ValuePointerKey] = new ValueLocation(IndexOffset: 0, Pointer: pointer);
        try { return LowerValue(expr: element, fieldKey: fieldKey, scope: scope); } finally { scope.Annotations[ValuePointerKey] = location; }
    }
}
