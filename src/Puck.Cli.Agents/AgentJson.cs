using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Puck.Cli.Agents;

/// <summary>
/// The one JSON contract of <c>puck agents --json</c> and the Operator's <c>puck_agent_*</c> tools: statuses, probe reports
/// and stats are written from their records by source-generated metadata, and the output schemas the Operator advertises
/// are exported from that same metadata, so what a tool says it returns and what it returns cannot drift apart.
/// </summary>
public static class AgentJson {
    private static readonly AgentContractContext Compact = new(options: new JsonSerializerOptions(options: AgentContractContext.Default.Options) { WriteIndented = false });
    private static readonly Lazy<JsonElement> StatusSchemaValue = new(valueFactory: static () => Schema(type: AgentContractContext.Default.AgentStatus));
    private static readonly Lazy<JsonElement> ProbeSchemaValue = new(valueFactory: static () => Schema(type: AgentContractContext.Default.AgentProbeReport));
    private static readonly Lazy<JsonElement> StatsSchemaValue = new(valueFactory: static () => Schema(type: AgentContractContext.Default.AgentStatsReport));

    /// <summary>Gets the schema of a status.</summary>
    public static JsonElement StatusSchema => StatusSchemaValue.Value;
    /// <summary>Gets the schema of a probe report.</summary>
    public static JsonElement ProbeSchema => ProbeSchemaValue.Value;
    /// <summary>Gets the schema of a stats report.</summary>
    public static JsonElement StatsSchema => StatsSchemaValue.Value;

    /// <summary>Writes a status.</summary>
    /// <param name="status">The status.</param>
    /// <param name="indented">Whether to indent it, or write it on one line.</param>
    /// <returns>The JSON.</returns>
    public static string Write(AgentStatus status, bool indented = true) => JsonSerializer.Serialize(jsonTypeInfo: (indented ? AgentContractContext.Default : Compact).AgentStatus, value: status);
    public static string Write(AgentRelayResult relay) => JsonSerializer.Serialize(jsonTypeInfo: AgentContractContext.Default.AgentRelayResult, value: relay);
    public static JsonElement Element(AgentRelayResult relay) => JsonSerializer.SerializeToElement(jsonTypeInfo: AgentContractContext.Default.AgentRelayResult, value: relay);
    /// <summary>Writes a probe report.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The JSON, indented.</returns>
    public static string Write(AgentProbeReport report) => JsonSerializer.Serialize(jsonTypeInfo: AgentContractContext.Default.AgentProbeReport, value: report);
    /// <summary>Writes a stats report.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The JSON, indented.</returns>
    public static string Write(AgentStatsReport report) => JsonSerializer.Serialize(jsonTypeInfo: AgentContractContext.Default.AgentStatsReport, value: report);
    /// <summary>Writes what a prune removed.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The JSON, indented.</returns>
    public static string Write(AgentPruneReport report) => JsonSerializer.Serialize(jsonTypeInfo: AgentContractContext.Default.AgentPruneReport, value: report);
    /// <summary>A status as a JSON element.</summary>
    /// <param name="status">The status.</param>
    /// <returns>The element.</returns>
    public static JsonElement Element(AgentStatus status) => JsonSerializer.SerializeToElement(jsonTypeInfo: AgentContractContext.Default.AgentStatus, value: status);
    /// <summary>A probe report as a JSON element.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The element.</returns>
    public static JsonElement Element(AgentProbeReport report) => JsonSerializer.SerializeToElement(jsonTypeInfo: AgentContractContext.Default.AgentProbeReport, value: report);
    /// <summary>A stats report as a JSON element.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The element.</returns>
    public static JsonElement Element(AgentStatsReport report) => JsonSerializer.SerializeToElement(jsonTypeInfo: AgentContractContext.Default.AgentStatsReport, value: report);

    // A record's schema as its metadata writes it: a CLI as one of the CLIs' names, and a member's description where its
    // record gives one.
    private static JsonElement Schema(JsonTypeInfo type) {
        var options = new JsonSchemaExporterOptions {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = static (context, node) => {
                if (context.TypeInfo.Type == typeof(AgentCli)) {
                    node = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. AgentCli.All.Select(selector: static cli => (JsonNode)cli.Name)]) };
                }
                if ((context.PropertyInfo?.AttributeProvider?.GetCustomAttributes(attributeType: typeof(DescriptionAttribute), inherit: false) is [DescriptionAttribute described, ..])) {
                    var schema = ((node as JsonObject) ?? []);

                    schema["description"] = described.Description;
                    node = schema;
                }
                return node;
            },
        };

        return JsonElement.Parse(json: JsonSchemaExporter.GetJsonSchemaAsNode(exporterOptions: options, typeInfo: type).ToJsonString());
    }
}

// What the store keeps: each record on its own, nulls left out (and so read back as null).
[JsonSerializable(typeof(AgentStoreWriter))]
[JsonSerializable(typeof(AgentStoreFormatRecord))]
[JsonSerializable(typeof(AgentRunRecord))]
[JsonSerializable(typeof(AgentTurnRecord))]
[JsonSerializable(typeof(AgentSupervisorRecord))]
[JsonSerializable(typeof(AgentProcessRecord))]
[JsonSerializable(typeof(AgentEndRecord))]
[JsonSerializable(typeof(AgentTurnSummary))]
[JsonSerializable(typeof(AgentChangeRecord))]
[JsonSerializable(typeof(AgentRelayRecord))]
[JsonSerializable(typeof(AgentRelayHold))]
[JsonSourceGenerationOptions(
    RespectRequiredConstructorParameters = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NewLine = "\n",
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true,
    WriteIndented = true
)]
internal sealed partial class AgentStoreContext : JsonSerializerContext;

// What callers read: every member written, null or not, so each one the schema requires is there.
[JsonSerializable(typeof(AgentStatus))]
[JsonSerializable(typeof(AgentRelayResult))]
[JsonSerializable(typeof(AgentProbeReport))]
[JsonSerializable(typeof(AgentStatsReport))]
[JsonSerializable(typeof(AgentPruneReport))]
[JsonSourceGenerationOptions(
    NewLine = "\n",
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true,
    WriteIndented = true
)]
internal sealed partial class AgentContractContext : JsonSerializerContext;
