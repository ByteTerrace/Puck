using Puck.Transpiler.Lowering;
using Puck.Transpiler.Units;
using System.Globalization;
using static Puck.Assets.BinaryCacheEntry;

namespace Puck.World.Transpiler.Lowering;

public sealed partial class WorldDocumentVocabulary {
    // The generated model supplies the types a lowering position can name. Reading a cache never loads a type.
    private static class KeptPositions {
        public static readonly Dictionary<Type, string> Names = WorldModelShape.Types
            .SelectMany(selector: static model => model.Members.Select(selector: static member => member.Type).Append(element: model.Type))
            .Append(element: typeof(WorldKey<>))
            .Distinct()
            .ToDictionary(keySelector: static type => type, elementSelector: static type => type.ToString());
        public static readonly Dictionary<string, Type> Types = Names.ToDictionary(
            keySelector: static pair => pair.Value, elementSelector: static pair => pair.Key, comparer: StringComparer.Ordinal);
    }

    string? IDocumentKeptVocabulary.PositionKey(object? position) {
        if (!ReferenceEquals(objA: this, objB: Instance)) { return null; }
        return position switch {
            null => string.Empty,
            _ when ReferenceEquals(objA: position, objB: FileReferencePosition) => "file",
            _ when ReferenceEquals(objA: position, objB: HashReferencePosition) => "hash",
            _ when ReferenceEquals(objA: position, objB: CartridgePosition) => "cartridge",
            _ when ReferenceEquals(objA: position, objB: CellNamePosition) => "cell",
            Type type => KeptPositions.Names.GetValueOrDefault(key: type),
            ModelContext model when KeptPositions.Names.TryGetValue(key: model.ModelType, value: out var name) => ("relaxed\0" + name),
            KeyedValueContext value => KeyedPositionKey(kind: "keyed", type: value.ValueType, unit: value.ValueUnit, clock: value.Clock),
            KeyedKeysContext keys => KeyedPositionKey(kind: "keys", type: keys.KeyType, unit: keys.ValueUnit, clock: keys.Clock),
            KeyedSectionContext section => KeyedPositionKey(kind: "clocked", type: section.SectionType, unit: null, clock: section.Clock),
            _ => null,
        };
    }

    private static string? KeyedPositionKey(string kind, Type type, FieldUnit? unit, string? clock) =>
        (KeptPositions.Names.TryGetValue(key: type, value: out var name)
            ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{kind}\0{name}\0{unit}\0{(clock?.Length ?? -1)}\0{clock}")
            : null);

    bool IDocumentKeptVocabulary.WritePosition(BinaryWriter writer, object position) {
        if (position is KeyedValueContext or KeyedKeysContext or KeyedSectionContext) {
            var type = ModelTypeOf(context: position)!;
            if (!KeptPositions.Names.TryGetValue(key: type, value: out var name)) { return false; }
            var (kind, unit, clock) = position switch {
                KeyedValueContext value => ("keyed", value.ValueUnit, value.Clock),
                KeyedKeysContext keys => ("keys", keys.ValueUnit, keys.Clock),
                KeyedSectionContext section => ("clocked", null, section.Clock),
                _ => throw new InvalidOperationException(),
            };
            writer.Write(value: kind);
            writer.Write(value: name);
            DocumentKeptEvaluations.WriteUnit(writer: writer, unit: unit);
            WriteOptionalText(writer: writer, text: clock);
            return true;
        }
        if (((IDocumentKeptVocabulary)this).PositionKey(position: position) is not { } key) { return false; }
        writer.Write(value: key);
        return true;
    }

    object IDocumentKeptVocabulary.ReadPosition(BinaryReader reader) {
        var key = reader.ReadString();
        if (key is "keyed" or "keys" or "clocked") {
            var type = PositionType(name: reader.ReadString());
            var unit = DocumentKeptEvaluations.ReadUnit(reader: reader);
            var clock = ReadOptionalText(reader: reader);
            return key switch {
                "keyed" => new KeyedValueContext(type, unit, clock),
                "keys" => new KeyedKeysContext(type, unit, clock),
                _ => new KeyedSectionContext(type, clock),
            };
        }
        return key switch {
            "file" => FileReferencePosition,
            "hash" => HashReferencePosition,
            "cartridge" => CartridgePosition,
            "cell" => CellNamePosition,
            _ when key.StartsWith(value: "relaxed\0", comparisonType: StringComparison.Ordinal) =>
                Relaxed(modelType: PositionType(name: key["relaxed\0".Length..])),
            _ => PositionType(name: key),
        };
    }

    private static Type PositionType(string name) => (KeptPositions.Types.GetValueOrDefault(key: name) ??
        throw new InvalidDataException(message: "Unknown kept world position."));

    bool IDocumentKeptVocabulary.WriteFact(BinaryWriter writer, IDocumentFact fact) {
        switch (fact) {
            case DocumentDirectoryFact:
                writer.Write(value: (byte)0);
                return true;
            case WorldDocumentView.NamedRowsFact named:
                writer.Write(value: (byte)1);
                writer.Write(value: named.Section);
                writer.Write(value: named.Array);
                writer.Write(value: named.Name);
                return true;
            case WorldDocumentView.RowFact row:
                writer.Write(value: (byte)2);
                writer.Write(value: row.Section);
                writer.Write(value: row.Array);
                WriteOptionalText(writer: writer, text: row.Name);
                WriteOptionalText(writer: writer, text: row.Field);
                return true;
            default:
                return false;
        }
    }

    IDocumentFact IDocumentKeptVocabulary.ReadFact(BinaryReader reader) => reader.ReadByte() switch {
        0 => DocumentDirectoryFact.Instance,
        1 => new WorldDocumentView.NamedRowsFact(reader.ReadString(), reader.ReadString(), reader.ReadString()),
        2 => new WorldDocumentView.RowFact(reader.ReadString(), reader.ReadString(), ReadOptionalText(reader: reader), ReadOptionalText(reader: reader)),
        _ => throw new InvalidDataException(message: "Unknown kept world fact."),
    };

    DocumentCatalogEncoding IDocumentKeptVocabulary.CatalogEncoding(string name) => name switch {
        _ when name == WorldShadeLowering.ShadePrograms.Name => WorldShadeLowering.ShadePrograms,
        _ when name == WorldDocumentEmitter.StateFamilies.Name => WorldDocumentEmitter.StateFamilies,
        _ when name == WorldDocumentEmitter.Enums.Name => WorldDocumentEmitter.Enums,
        _ when name == WorldDocumentEmitter.ClockUnits.Name => WorldDocumentEmitter.ClockUnits,
        _ when name == WorldDocumentEmitter.PoolBindingEncoding.Name => WorldDocumentEmitter.PoolBindingEncoding,
        _ => throw new InvalidDataException(message: "Unknown kept catalog encoding."),
    };
}
