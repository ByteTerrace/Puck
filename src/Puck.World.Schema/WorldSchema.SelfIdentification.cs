using System.Text.Json.Nodes;

namespace Puck.World;

public static partial class WorldSchema {
    // A checked-in file carries no commit: the commit it is generated at cannot equal the one that first checks it
    // in (that commit does not exist while the file is being written), so a stamped file could never match its own
    // regeneration. The bundle, which nothing checks in, carries the schema's content identity and, as provenance, the
    // commit (see StampBundleIdentity).
    private static void ApplySelfIdentification(JsonObject root, string schemaVersion) {
        var identity = new JsonObject {
            ["schemaVersion"] = schemaVersion,
            ["generator"] = $"{nameof(Puck)}.{nameof(World)}.{nameof(WorldSchema)}",
        };

        // Reinserted right after "$id" (the identity block reads together) rather than appended, so a person
        // opening the file sees what generated it before the document shape begins.
        var existing = root.ToList();

        root.Clear();

        foreach (var (key, value) in existing) {
            root.Add(
                propertyName: key,
                value: value
            );

            if (string.Equals(
                a: key,
                b: "$id",
                comparisonType: StringComparison.Ordinal
            )) {
                root.Add(
                    propertyName: "x-puck",
                    value: identity
                );
            }
        }

        if (root["properties"]?["schema"] is JsonObject schemaNode) {
            schemaNode["const"] = schemaVersion;
        }
    }
    /// <summary>Stamps the bundle's <c>x-puck.identity</c> with the content identity of the schema it bundles, the value
    /// an engine built with that schema reports (<see cref="BuiltIdentity"/>), and its <c>x-puck.commit</c> with the
    /// commit this generator was built at, which is provenance only.</summary>
    private static void StampBundleIdentity(JsonObject root, SplitSchema split) {
        if (root["x-puck"] is JsonObject identity) {
            identity["identity"] = IdentityOf(split: split);
            identity["commit"] = (SourceRevision ?? "unknown");
        }
    }

    /// <summary>Gets the commit the running executable was built at (<see cref="Puck.Hosting.BuildStamp.Running"/>), or
    /// <see langword="null"/> for a build outside a git tree or a host whose runtime configuration does not carry one.</summary>
    public static string? SourceRevision => Puck.Hosting.BuildStamp.Running.Revision;
    /// <summary>The runtime configuration property an executable's build stamps with the content identity of the world
    /// schema it was built with (<see cref="BuiltIdentity"/>), read from the checked-in <see cref="IdentityFileName"/>.</summary>
    public const string BuiltIdentityKey = "Puck.WorldSchemaIdentity";
    /// <summary>The file, beside the root schema file, that holds the schema's content identity (<see cref="IdentityOf"/>)
    /// as one line: <c>puck generate schema</c> writes it with the schema's files and <c>puck generate schema --check</c> compares it, and an
    /// executable that reports the schema it was built with reads it at build time (<see cref="BuiltIdentityKey"/>).</summary>
    public const string IdentityFileName = $"{SchemaId}.identity";

    /// <summary>Gets the content identity of the world schema the running executable was built with, from its runtime
    /// configuration (<see cref="BuiltIdentityKey"/>), or <see langword="null"/> for an executable whose build does not stamp
    /// one.</summary>
    public static string? BuiltIdentity => ((AppContext.GetData(name: BuiltIdentityKey) is string { Length: > 0 } identity) ? identity : null);
    /// <summary>Returns the content identity of a generated schema: the persisted identity
    /// (<see cref="Puck.Maths.IdentityKeyBuilder"/>) of its files as <see cref="SplitSchema.Files"/> names and writes them,
    /// each name and text framed in that order. Two trees whose generated schemas agree have one identity, whatever else
    /// differs between their commits.</summary>
    /// <param name="split">The generated schema.</param>
    /// <returns>The identity as <see cref="Puck.Maths.IdentityKeyBuilder.HexLength"/> lowercase hexadecimal digits.</returns>
    public static string IdentityOf(SplitSchema split) {
        var key = new Puck.Maths.IdentityKeyBuilder();

        foreach (var (name, text) in split.Files) {
            key.AppendFramed(text: name);
            key.AppendFramed(text: text);
        }

        return key.Hex();
    }
}
