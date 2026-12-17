// The rules for what Steam asks a game to ignore, and the file that names the controller behind each of Steam's virtual
// pads, follow SDL's SDL_gamepad.c (SDL_ShouldIgnoreGamepad) and SDL_steam_virtual_gamepad.c, Copyright (C) 1997-2026
// Sam Lantinga, used under the zlib license. This is an altered version.

using System.Globalization;
using Puck.Input.Devices;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>A controller behind one of Steam's virtual pads.</summary>
/// <param name="Name">Steam's name for it, which can be one of Steam's own text tokens (<c>#…</c>).</param>
/// <param name="VendorId">The controller's vendor id.</param>
/// <param name="ProductId">The controller's product id.</param>
/// <param name="Type">Steam's name for its family, such as <c>ps5</c>.</param>
/// <param name="Handle">Steam's handle for it, the same across reconnects and Steam restarts.</param>
internal sealed record SteamPad(string Name, ushort VendorId, ushort ProductId, string Type, ulong Handle) {
    /// <summary>The controller's family. Steam's own family name places a controller the engine does not know by its
    /// identity, so a DualShock 4 still shows PlayStation buttons.</summary>
    public GamepadType Family => (GamepadFamilyCatalog.Classify(
        productId: ProductId,
        vendorId: VendorId
    ) switch {
        GamepadType.Unknown => Type switch {
            "ps3" or "ps4" or "ps5" => GamepadType.PlayStation5,
            "switchpro" or "joyconpair" or "joyconleft" or "joyconright" => GamepadType.SwitchPro,
            "xbox360" or "xboxone" => GamepadType.XboxOne,
            _ => GamepadType.Unknown,
        },
        var family => family,
    });
    /// <summary>Whether Steam sends this controller's face buttons by label rather than place. It does for Nintendo
    /// controllers, whose A is on the right, so that a game expecting an Xbox pad shows the letter that is printed there
    /// (SDL <c>ShouldSwapFaceButtons</c>).</summary>
    public bool SendsFaceButtonsByLabel => (Family == GamepadType.SwitchPro);
}
/// <summary>The controllers behind Steam's virtual pads, by slot, as Steam lists them in an INI file: a
/// <c>[slot N]</c> section each, with <c>name</c>, <c>VID</c>, <c>PID</c>, <c>type</c> and <c>handle</c>.</summary>
internal static class SteamPadListing {
    /// <summary>Parses the file.</summary>
    /// <param name="text">The file's text, or <see langword="null"/> when there is none.</param>
    /// <returns>The controllers by slot.</returns>
    public static IReadOnlyDictionary<int, SteamPad> Parse(string? text) {
        var pads = new Dictionary<int, SteamPad>();
        var slot = -1;
        var pad = Empty;

        foreach (var line in (text ?? string.Empty).AsSpan().EnumerateLines()) {
            if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[slot ") && line.EndsWith(value: ']')) {
                Add();
                pad = Empty;
                slot = (int.TryParse(provider: CultureInfo.InvariantCulture, result: out var next, s: line[6..^1]) ? next : -1);

                continue;
            }

            var equals = line.IndexOf(value: '=');

            if (equals < 0) {
                continue;
            }

            var value = line[(equals + 1)..];

            pad = line[..equals] switch {
                "name" => pad with { Name = value.ToString() },
                "type" => pad with { Type = value.ToString() },
                "VID" => pad with { VendorId = ((ushort)ParseNumber(text: value)) },
                "PID" => pad with { ProductId = ((ushort)ParseNumber(text: value)) },
                "handle" => pad with { Handle = ParseNumber(text: value) },
                _ => pad,
            };
        }

        Add();

        return pads;

        void Add() {
            if (slot >= 0) {
                _ = pads.TryAdd(key: slot, value: pad);
            }
        }
    }

    private static SteamPad Empty => new(Handle: 0UL, Name: string.Empty, ProductId: 0, Type: string.Empty, VendorId: 0);

    private static ulong ParseNumber(ReadOnlySpan<char> text) {
        var isHexadecimal = text.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: "0x");

        return (ulong.TryParse(
            provider: CultureInfo.InvariantCulture,
            result: out var value,
            s: (isHexadecimal ? text[2..] : text),
            style: (isHexadecimal ? NumberStyles.HexNumber : NumberStyles.Integer)
        ) ? value : 0UL);
    }
}
/// <summary>What Steam told this process about controllers when it started it.</summary>
/// <param name="IsLaunched">Whether Steam started this process.</param>
/// <param name="AllowsVirtualPads">Whether the game is to read Steam's virtual pads.</param>
/// <param name="Ignored">The controllers the game is to leave alone, because Steam reads them for it.</param>
/// <param name="Only">The only real controllers the game may read; empty when Steam names none.</param>
/// <param name="ListingPath">The file that names the controller behind each virtual pad, or <see langword="null"/>.</param>
/// <param name="AppId">The id Steam gave the game, a shortcut's included, or <see langword="null"/>.</param>
/// <remarks>Steam's variables name every controller it supports, plugged in or not, and are the same when the player turned
/// Steam Input off for the game (seen on SteamOS 3.8). Only Steam's own settings file tells the two apart
/// (<see cref="TurnedOffBy"/>).</remarks>
internal sealed record SteamInputEnvironment(
    bool IsLaunched,
    bool AllowsVirtualPads,
    IReadOnlySet<(ushort VendorId, ushort ProductId)> Ignored,
    IReadOnlySet<(ushort VendorId, ushort ProductId)> Only,
    string? ListingPath,
    string? AppId
) {
    private const string AllowVirtualPads = "SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD";
    private const string IgnoreDevices = "SDL_GAMECONTROLLER_IGNORE_DEVICES";
    private const string IgnoreDevicesExcept = "SDL_GAMECONTROLLER_IGNORE_DEVICES_EXCEPT";
    private const string Listing = "SteamVirtualGamepadInfo";

    private static readonly HashSet<(ushort VendorId, ushort ProductId)> NoIdentities = [];

    /// <summary>Reads the environment.</summary>
    /// <param name="variable">Reads an environment variable.</param>
    /// <param name="file">Reads a text file, or <see langword="null"/> when there is none.</param>
    /// <returns>What Steam said.</returns>
    public static SteamInputEnvironment Read(Func<string, string?> variable, Func<string, string?> file) {
        var isLaunched = (
            (variable(arg: AllowVirtualPads) is not null) ||
            (variable(arg: Listing) is not null) ||
            (variable(arg: "SteamGameId") is not null) ||
            (variable(arg: "SteamAppId") is not null)
        );
        var listing = variable(arg: Listing);

        // Steam keeps one file for every game, so a process it did not start can still learn which controllers it holds.
        if (
            !isLaunched &&
            (variable(arg: "HOME") is { Length: > 0 } home)
        ) {
            listing = $"{home}/.steam/steam/config/virtualgamepadinfo.txt";
        }

        return new SteamInputEnvironment(
            AppId: variable(arg: "SteamAppId"),
            AllowsVirtualPads: ReadBoolean(text: variable(arg: AllowVirtualPads)),
            Ignored: ReadIdentities(file: file, text: variable(arg: IgnoreDevices)),
            IsLaunched: isLaunched,
            ListingPath: (string.IsNullOrEmpty(value: listing) ? null : listing),
            Only: ReadIdentities(file: file, text: variable(arg: IgnoreDevicesExcept))
        );
    }

    /// <summary>What is left of this when the player turned Steam Input off for the game: Steam started it, offers no pad of
    /// its own and withholds none.</summary>
    /// <param name="settings">The text of the player's <c>localconfig.vdf</c>, or <see langword="null"/>.</param>
    /// <returns>This, or the environment of a game without Steam Input.</returns>
    public SteamInputEnvironment TurnedOffBy(string? settings) => ((
        IsLaunched &&
        (AppId is { Length: > 0 } id) &&
        (settings is not null) &&
        (SteamKeyValues.Find(settings, "UserLocalConfigStore", "apps", id, "UseSteamControllerConfig") == "0")
    )
        ? (this with { AllowsVirtualPads = false, Ignored = NoIdentities, Only = NoIdentities })
        : this
    );
    /// <summary>Whether Steam asked the game to leave a real controller alone.</summary>
    /// <param name="vendorId">The controller's vendor id.</param>
    /// <param name="productId">The controller's product id.</param>
    /// <returns><see langword="true"/> when the list of exceptions is set and leaves it out, or when the list of ignored
    /// controllers names it.</returns>
    public bool Withholds(ushort vendorId, ushort productId) => ((Only.Count > 0)
        ? !Only.Contains(item: (vendorId, productId))
        : Ignored.Contains(item: (vendorId, productId))
    );

    // SDL_GetStringBoolean: anything set but "0" and "false" is true.
    private static bool ReadBoolean(string? text) => (
        !string.IsNullOrEmpty(value: text) &&
        (text != "0") &&
        !text.Equals(comparisonType: StringComparison.OrdinalIgnoreCase, value: "false")
    );
    // A comma-separated list of 0xVVVV/0xPPPP pairs, or @file naming a file that holds one.
    private static HashSet<(ushort VendorId, ushort ProductId)> ReadIdentities(string? text, Func<string, string?> file) {
        var identities = new HashSet<(ushort VendorId, ushort ProductId)>();

        if (text is ['@', .. var path]) {
            text = file(arg: path);
        }

        foreach (var entry in (text ?? string.Empty).Split(options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), separator: [',', '\n', '\r'])) {
            var fields = entry.Split(separator: '/');

            if (
                (fields.Length == 2) &&
                TryReadId(id: out var vendorId, text: fields[0]) &&
                TryReadId(id: out var productId, text: fields[1])
            ) {
                _ = identities.Add(item: (vendorId, productId));
            }
        }

        return identities;
    }
    private static bool TryReadId(string text, out ushort id) => ushort.TryParse(
        provider: CultureInfo.InvariantCulture,
        result: out id,
        s: (text.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: "0x") ? text.AsSpan(start: 2) : text),
        style: NumberStyles.HexNumber
    );
}
