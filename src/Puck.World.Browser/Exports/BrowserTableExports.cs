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
/// <summary>The <c>TableFrame</c> export's result envelope: a surface laid out for the table's seat.</summary>
public readonly record struct BrowserTableFrameResult(bool Ok, Puck.World.Interface.InterfaceFrame? Frame, string? Error);
/// <summary>The <c>TableActivate</c> export's result envelope: whether the activation submitted a write.</summary>
public readonly record struct BrowserTableActivateResult(bool Ok, bool Submitted, string? Error);

public static partial class BrowserExports {
    private static int NextTableDirectory;

    /// <summary>Boots a world's authority in the tab over a standalone document, for the one seat the page plays as: a
    /// table world a player plays. Every later read and write of the table is that seat's.</summary>
    /// <param name="json">The document's UTF-8 JSON text.</param>
    /// <param name="seat">The seat's principal token (<c>seat1</c>).</param>
    /// <returns><c>{ok, handle, rateHz}</c>, or <c>{ok:false, errors[]}</c> when the document does not validate, or
    /// <c>{ok:false, error}</c> when the seat is no principal or the authority refuses the document.</returns>
    [JSExport]
    public static string TableOpen(string json, string seat) {
        var errors = new List<string>();

        if (!PrincipalTokens.TryParse(
            principal: out var player,
            token: seat
        )) {
            return Write(
                info: BrowserExportsJsonContext.Default.BrowserTableOpenResult,
                value: new BrowserTableOpenResult(Error: $"'{seat}' is not a principal token.", Errors: null, Handle: null, Ok: false, RateHz: 0)
            );
        }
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
                seat: player,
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
    /// <summary>Reads rows of a running table as its seat may read them.</summary>
    /// <param name="handle">The table's handle.</param>
    /// <param name="rowsJson">A JSON array of the row names the seat's presentation reads.</param>
    /// <returns><c>{ok, rows[]}</c>.</returns>
    [JSExport]
    public static string TableView(string handle, string rowsJson) {
        if (!BrowserRegistry<BrowserTable>.TryGet(
            entry: out var table,
            handle: ParseHandle(handle: handle)
        )) {
            return Write(
                info: BrowserExportsJsonContext.Default.BrowserTableViewResult,
                value: new BrowserTableViewResult(Error: NoSuchTable(handle: handle), Ok: false, Rows: null)
            );
        }

        var names = System.Text.Json.JsonSerializer.Deserialize(
            jsonTypeInfo: BrowserExportsJsonContext.Default.StringArray,
            utf8Json: Utf8(text: rowsJson)
        ) ?? [];
        var rows = table!.View(rows: new HashSet<string>(collection: names, comparer: StringComparer.Ordinal));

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
    /// <summary>Submits one cell write to a running table as its seat, as the seat's console would; it applies at the next
    /// <c>TableStep</c>, whose result carries the decision.</summary>
    /// <param name="handle">The table's handle.</param>
    /// <param name="row">The row's name.</param>
    /// <param name="key">The cell's key.</param>
    /// <param name="value">The value, in the row's console spelling.</param>
    /// <returns><c>{ok, error?}</c>.</returns>
    [JSExport]
    public static string TableWrite(string handle, string row, string key, string value) {
        if (!BrowserRegistry<BrowserTable>.TryGet(
            entry: out var table,
            handle: ParseHandle(handle: handle)
        )) {
            return Write(info: BrowserExportsJsonContext.Default.BrowserOutcome, value: new BrowserOutcome(Error: NoSuchTable(handle: handle), Ok: false));
        }

        table!.Write(
            key: key,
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

    /// <summary>Sets the font every table's interface surfaces measure and place their text in, the font the host draws
    /// the glyphs with.</summary>
    /// <param name="base64">The TrueType or OpenType file, base64-encoded.</param>
    /// <returns><c>{ok, error?}</c>.</returns>
    [JSExport]
    public static string InterfaceFont(string base64) {
        try {
            SurfaceFont = Puck.World.Interface.InterfaceFont.Parse(bytes: Convert.FromBase64String(s: base64));
        } catch (Exception exception) when (exception is FormatException or InvalidDataException) {
            return Write(info: BrowserExportsJsonContext.Default.BrowserOutcome, value: new BrowserOutcome(Error: exception.Message, Ok: false));
        }

        return Write(info: BrowserExportsJsonContext.Default.BrowserOutcome, value: new BrowserOutcome(Error: null, Ok: true));
    }
    /// <summary>Lays one of a running table's interface surfaces out for a viewport, as its seat is shown it.</summary>
    /// <param name="handle">The table's handle.</param>
    /// <param name="surface">The surface's id.</param>
    /// <param name="width">The viewport's width in the host's units, a decimal string.</param>
    /// <param name="height">The viewport's height in the host's units, a decimal string.</param>
    /// <returns><c>{ok, frame}</c>.</returns>
    [JSExport]
    public static string TableFrame(string handle, string surface, string width, string height) {
        if (!TryTableAndFont(error: out var error, font: out var font, handle: handle, table: out var table)) {
            return Write(info: BrowserExportsJsonContext.Default.BrowserTableFrameResult, value: new BrowserTableFrameResult(Error: error, Frame: null, Ok: false));
        }
        if (!float.TryParse(s: width, style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var viewportWidth) || !float.IsFinite(f: viewportWidth) || (viewportWidth <= 0f) ||
            !float.TryParse(s: height, style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var viewportHeight) || !float.IsFinite(f: viewportHeight) || (viewportHeight <= 0f)) {
            return Write(info: BrowserExportsJsonContext.Default.BrowserTableFrameResult, value: new BrowserTableFrameResult(Error: $"viewport '{width}' by '{height}' is not two positive lengths.", Frame: null, Ok: false));
        }

        var frame = table!.Frame(font: font!, height: viewportHeight, surfaceId: surface, width: viewportWidth);

        return Write(
            info: BrowserExportsJsonContext.Default.BrowserTableFrameResult,
            value: ((frame is null)
                ? new BrowserTableFrameResult(Error: $"the table's document authors no interface surface '{surface}'.", Frame: null, Ok: false)
                : new BrowserTableFrameResult(Error: null, Frame: frame, Ok: true))
        );
    }
    /// <summary>Activates a node of a running table's interface surface as its seat: the one path a tap, a key, a native
    /// control and a headless verb all take. A button that still stands submits its write, decided at the next
    /// <c>TableStep</c>.</summary>
    /// <param name="handle">The table's handle.</param>
    /// <param name="surface">The surface's id.</param>
    /// <param name="node">The node's instance id, as a frame named it.</param>
    /// <returns><c>{ok, submitted}</c>.</returns>
    [JSExport]
    public static string TableActivate(string handle, string surface, string node) {
        if (!TryTableAndFont(error: out var error, font: out var font, handle: handle, table: out var table)) {
            return Write(info: BrowserExportsJsonContext.Default.BrowserTableActivateResult, value: new BrowserTableActivateResult(Error: error, Ok: false, Submitted: false));
        }

        return Write(
            info: BrowserExportsJsonContext.Default.BrowserTableActivateResult,
            value: new BrowserTableActivateResult(Error: null, Ok: true, Submitted: table!.Activate(font: font!, nodeId: node, surfaceId: surface))
        );
    }

    private static Puck.World.Interface.InterfaceFont? SurfaceFont;

    private static bool TryTableAndFont(string handle, out BrowserTable? table, out Puck.World.Interface.InterfaceFont? font, out string? error) {
        font = SurfaceFont;
        error = null;

        if (!BrowserRegistry<BrowserTable>.TryGet(entry: out table, handle: ParseHandle(handle: handle))) {
            error = NoSuchTable(handle: handle);

            return false;
        }
        if (font is null) {
            error = "no interface font is set (InterfaceFont).";

            return false;
        }

        return true;
    }
    private static string NoSuchTable(string handle) => $"handle '{handle}' names no running table (never opened, or already closed).";
}
