using System.Globalization;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json.Serialization;
using Puck.World.Browser.Engine;
using Puck.World.Protocol;

namespace Puck.World.Browser.Exports;

/// <summary>One cell of a table row as a player reads it: its key, its value as a decimal string, its text for a
/// text row, and whether it is an anonymous back standing for a cell the player may not read.</summary>
public readonly record struct BrowserTableCell(string Key, string Value, string? Text, bool Hidden);
/// <summary>One table row as a player reads it, with the count of cells its policy withheld from that player.</summary>
public readonly record struct BrowserTableRow(string Name, string Kind, IReadOnlyList<BrowserTableCell> Cells, int HiddenCount);
/// <summary>The <c>TableOpen</c> export's result envelope: the running table's handle and the ticks a second its
/// document runs at, or the document's errors.</summary>
public readonly record struct BrowserTableOpenResult(bool Ok, string? Handle, int RateHz, IReadOnlyList<BrowserErrorPath>? Errors, string? Error);
/// <summary>The <c>TableStep</c> export's result envelope: the last completed tick and the decision on the latest
/// drained write.</summary>
public readonly record struct BrowserTableStepResult(bool Ok, [property: JsonConverter(typeof(UInt64AsStringJsonConverter))] ulong Tick, BrowserTableWrite? LastWrite, string? Error);
/// <summary>The <c>TableView</c> export's result envelope.</summary>
public readonly record struct BrowserTableViewResult(bool Ok, IReadOnlyList<BrowserTableRow>? Rows, string? Error);

public static partial class BrowserExports {
    private static int NextTableDirectory;

    /// <summary>Boots a world's authority in the tab over a standalone document: a table world a player plays.</summary>
    /// <param name="json">The document's UTF-8 JSON text.</param>
    /// <returns><c>{ok, handle}</c>, or <c>{ok:false, errors[]}</c> when the document does not validate, or
    /// <c>{ok:false, error}</c> when the authority refuses it.</returns>
    [JSExport]
    public static string TableOpen(string json) {
        var errors = new List<string>();

        if (!BrowserParser.TryParseAndValidate(
            definition: out var definition,
            deferred: new List<string>(),
            errors: errors,
            utf8Json: Utf8(text: json)
        )) {
            return Write(
                info: BrowserExportsJsonContext.Default.BrowserTableOpenResult,
                value: new BrowserTableOpenResult(
                    Error: null,
                    Errors: [.. errors.Select(selector: BrowserErrorPaths.Split)],
                    Handle: null,
                    Ok: false,
                    RateHz: 0
                )
            );
        }

        BrowserTable table;

        try {
            table = new BrowserTable(
                definition: definition!,
                stateDirectory: $"/tables/{++NextTableDirectory}"
            );
        } catch (ArgumentException exception) {
            return Write(
                info: BrowserExportsJsonContext.Default.BrowserTableOpenResult,
                value: new BrowserTableOpenResult(
                    Error: exception.Message,
                    Errors: null,
                    Handle: null,
                    Ok: false,
                    RateHz: 0
                )
            );
        }

        return Write(
            info: BrowserExportsJsonContext.Default.BrowserTableOpenResult,
            value: new BrowserTableOpenResult(
                Error: null,
                Errors: null,
                Handle: BrowserRegistry<BrowserTable>.Add(entry: table).ToString(provider: CultureInfo.InvariantCulture),
                Ok: true,
                RateHz: table.RateHz
            )
        );
    }
    /// <summary>Advances a running table by whole ticks.</summary>
    /// <param name="handle">The table's handle.</param>
    /// <param name="ticks">The ticks to advance, a decimal string of at least one.</param>
    /// <returns><c>{ok, tick, lastWrite}</c>.</returns>
    [JSExport]
    public static string TableStep(string handle, string ticks) {
        if (!BrowserRegistry<BrowserTable>.TryGet(
            entry: out var table,
            handle: ParseHandle(handle: handle)
        )) {
            return Write(
                info: BrowserExportsJsonContext.Default.BrowserTableStepResult,
                value: new BrowserTableStepResult(Error: NoSuchTable(handle: handle), LastWrite: null, Ok: false, Tick: 0UL)
            );
        }
        if (!int.TryParse(
            provider: CultureInfo.InvariantCulture,
            result: out var count,
            s: ticks,
            style: NumberStyles.None
        ) || (count < 1)) {
            return Write(
                info: BrowserExportsJsonContext.Default.BrowserTableStepResult,
                value: new BrowserTableStepResult(Error: $"ticks '{ticks}' is not a whole number of at least one.", LastWrite: null, Ok: false, Tick: 0UL)
            );
        }

        table!.Step(ticks: count);

        return Write(
            info: BrowserExportsJsonContext.Default.BrowserTableStepResult,
            value: new BrowserTableStepResult(Error: null, LastWrite: table.LastWrite, Ok: true, Tick: table.Tick)
        );
    }
    /// <summary>Reads rows of a running table as one player may read them.</summary>
    /// <param name="handle">The table's handle.</param>
    /// <param name="principal">The reading player's principal token (<c>seat1</c>).</param>
    /// <param name="rowsJson">A JSON array of the row names the reader's presentation reads.</param>
    /// <returns><c>{ok, rows[]}</c>.</returns>
    [JSExport]
    public static string TableView(string handle, string principal, string rowsJson) {
        if (!BrowserRegistry<BrowserTable>.TryGet(
            entry: out var table,
            handle: ParseHandle(handle: handle)
        )) {
            return Write(
                info: BrowserExportsJsonContext.Default.BrowserTableViewResult,
                value: new BrowserTableViewResult(Error: NoSuchTable(handle: handle), Ok: false, Rows: null)
            );
        }
        if (!PrincipalTokens.TryParse(
            principal: out var reader,
            token: principal
        )) {
            return Write(
                info: BrowserExportsJsonContext.Default.BrowserTableViewResult,
                value: new BrowserTableViewResult(Error: $"'{principal}' is not a principal token.", Ok: false, Rows: null)
            );
        }

        var names = System.Text.Json.JsonSerializer.Deserialize(
            jsonTypeInfo: BrowserExportsJsonContext.Default.StringArray,
            utf8Json: Utf8(text: rowsJson)
        ) ?? [];
        var rows = table!.View(
            recipient: reader,
            rows: new HashSet<string>(collection: names, comparer: StringComparer.Ordinal)
        );

        return Write(
            info: BrowserExportsJsonContext.Default.BrowserTableViewResult,
            value: new BrowserTableViewResult(
                Error: null,
                Ok: true,
                Rows: [.. rows.Select(selector: static row => new BrowserTableRow(
                    Cells: [.. row.Cells.Select(selector: static cell => new BrowserTableCell(
                        Hidden: cell.Hidden,
                        Key: cell.Key,
                        Text: cell.Text,
                        Value: cell.Value.ToString(provider: CultureInfo.InvariantCulture)
                    ))],
                    HiddenCount: row.HiddenCount,
                    Kind: row.Kind.ToString(),
                    Name: row.Name
                ))]
            )
        );
    }
    /// <summary>Submits one cell write to a running table as a player; it applies at the next <c>TableStep</c>, whose
    /// result carries the decision.</summary>
    /// <param name="handle">The table's handle.</param>
    /// <param name="principal">The writing player's principal token (<c>seat1</c>).</param>
    /// <param name="row">The row's name.</param>
    /// <param name="key">The cell's key.</param>
    /// <param name="value">The value, in the row's console spelling.</param>
    /// <returns><c>{ok, error?}</c>.</returns>
    [JSExport]
    public static string TableWrite(string handle, string principal, string row, string key, string value) {
        if (!BrowserRegistry<BrowserTable>.TryGet(
            entry: out var table,
            handle: ParseHandle(handle: handle)
        )) {
            return Write(info: BrowserExportsJsonContext.Default.BrowserOutcome, value: new BrowserOutcome(Error: NoSuchTable(handle: handle), Ok: false));
        }
        if (!PrincipalTokens.TryParse(
            principal: out var writer,
            token: principal
        )) {
            return Write(info: BrowserExportsJsonContext.Default.BrowserOutcome, value: new BrowserOutcome(Error: $"'{principal}' is not a principal token.", Ok: false));
        }

        table!.Write(
            key: key,
            principal: writer,
            row: row,
            value: value
        );

        return Write(info: BrowserExportsJsonContext.Default.BrowserOutcome, value: new BrowserOutcome(Error: null, Ok: true));
    }
    /// <summary>Hashes a running table's state store.</summary>
    /// <param name="handle">The table's handle.</param>
    /// <returns><c>{ok, hash, error?}</c>.</returns>
    [JSExport]
    public static string TableHash(string handle) => Write(
        info: BrowserExportsJsonContext.Default.BrowserStateHashResult,
        value: (BrowserRegistry<BrowserTable>.TryGet(entry: out var table, handle: ParseHandle(handle: handle))
            ? new BrowserStateHashResult(Error: null, Hash: table!.StateHash(), Ok: true)
            : new BrowserStateHashResult(Error: NoSuchTable(handle: handle), Hash: 0UL, Ok: false))
    );
    /// <summary>Stops a running table and releases its handle.</summary>
    /// <param name="handle">The table's handle.</param>
    /// <returns><c>{ok}</c>.</returns>
    [JSExport]
    public static string TableClose(string handle) => Write(
        info: BrowserExportsJsonContext.Default.BrowserOutcome,
        value: new BrowserOutcome(Error: null, Ok: BrowserRegistry<BrowserTable>.Release(handle: ParseHandle(handle: handle)))
    );

    private static string NoSuchTable(string handle) => $"handle '{handle}' names no running table (never opened, or already closed).";
}
