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
    private static T AtValuePointer<T>(DocumentScope scope, string? pointer, Func<T> lower, int indexOffset = 0) {
        if (pointer is null) { return lower(); }
        var previous = scope.Annotations.GetValueOrDefault(key: ValuePointerKey);

        scope.Annotations[ValuePointerKey] = new ValueLocation(IndexOffset: indexOffset, Pointer: pointer);
        try { return lower(); } finally { scope.Annotations[ValuePointerKey] = previous; }
    }
    private static JsonNode? LowerElement(ExpressionNode element, DocumentScope scope, string? fieldKey, int index) {
        if (scope.Annotations.GetValueOrDefault(key: ValuePointerKey) is ValueLocation location) { index += location.IndexOffset; }
        var pointer = ValueChild(scope: scope, member: index.ToString(provider: System.Globalization.CultureInfo.InvariantCulture));

        if (pointer is not null) { scope.SourceMap?.RegisterValue(jsonPointer: pointer, span: element.Span, form: DocumentValueForm.Unclassified); }
        return AtValuePointer(scope: scope, pointer: pointer, lower: () => LowerValue(expr: element, fieldKey: fieldKey, scope: scope));
    }
}
