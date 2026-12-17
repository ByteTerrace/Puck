namespace Puck.Input.Devices;

/// <summary>The declared <see cref="GamepadType"/> vocabulary, derived from the enum itself — the icon badge-override
/// family-name hook resolves here — and the USB identities that name each family.</summary>
public static class GamepadFamilyCatalog {
    private const ushort ProductDualSense = 0x0CE6;     // same over USB and Bluetooth
    private const ushort ProductDualSenseEdge = 0x0DF2;
    private const ushort ProductSteamControllerDongle = 0x1142;  // wireless receiver; up to four slots
    private const ushort ProductSteamControllerWired = 0x1102;
    private const ushort ProductSteamDeck = 0x1205;      // the built-in controls, LCD and OLED alike
    private const ushort ProductSwitchPro = 0x2009;      // same over USB and Bluetooth
    // The 2026 "Triton" pad: wired, Bluetooth LE, the Proteus puck receiver (four slots) and the Nereid dongle.
    private const ushort ProductTritonBluetooth = 0x1303;
    private const ushort ProductTritonNereid = 0x1305;
    private const ushort ProductTritonPuck = 0x1304;
    private const ushort ProductTritonWired = 0x1302;
    private const ushort ProductXboxSeriesBluetooth = 0x0B13;
    private const ushort ProductXboxSeriesUsb = 0x0B12;
    private const ushort SteamControllerUsage = 0x0001;
    // Steam's controllers report their state on a vendor-defined HID collection, not a generic-desktop gamepad one: page
    // 0xFF00 on the Steam Controller and the Triton, 0xFFFF on the Steam Deck.
    private const ushort SteamControllerUsagePage = 0xFF00;
    private const ushort SteamDeckUsagePage = 0xFFFF;

    /// <summary>Microsoft's USB vendor id.</summary>
    public const ushort VendorMicrosoft = 0x045E;
    /// <summary>Nintendo's USB vendor id.</summary>
    public const ushort VendorNintendo = 0x057E;
    /// <summary>Sony's USB vendor id.</summary>
    public const ushort VendorSony = 0x054C;
    /// <summary>Valve's USB vendor id.</summary>
    public const ushort VendorValve = 0x28DE;

    /// <summary>Gets the number of declared non-<see cref="GamepadType.Unknown"/> families — the true cardinality a
    /// per-badge family-override ceiling equals.</summary>
    public static int Count { get; } = ComputeCount();

    private static int ComputeCount() {
        var count = 0;

        foreach (var value in Enum.GetValues<GamepadType>()) {
            if (value != GamepadType.Unknown) {
                count++;
            }
        }

        return count;
    }

    /// <summary>Names the family a USB or Bluetooth identity belongs to.</summary>
    /// <param name="vendorId">The vendor id.</param>
    /// <param name="productId">The product id.</param>
    /// <returns>The family, or <see cref="GamepadType.Unknown"/> for an identity no family claims.</returns>
    public static GamepadType Classify(ushort vendorId, ushort productId) => (vendorId, productId) switch {
        (VendorValve, ProductSteamDeck) => GamepadType.SteamDeck,
        (VendorValve, ProductSteamControllerWired or ProductSteamControllerDongle) => GamepadType.SteamController,
        (VendorValve, ProductTritonWired or ProductTritonBluetooth or ProductTritonPuck or ProductTritonNereid) => GamepadType.SteamControllerTriton,
        (VendorSony, ProductDualSense or ProductDualSenseEdge) => GamepadType.PlayStation5,
        (VendorNintendo, ProductSwitchPro) => GamepadType.SwitchPro,
        (VendorMicrosoft, ProductXboxSeriesUsb or ProductXboxSeriesBluetooth) => GamepadType.XboxSeries,
        (VendorMicrosoft, _) => GamepadType.XboxOne,
        _ => GamepadType.Unknown,
    };
    /// <summary>Whether the engine reads a family through its own HID parser.</summary>
    /// <param name="family">The family.</param>
    /// <returns><see langword="true"/> for a family with a parser; Xbox pads speak no HID the engine reads.</returns>
    public static bool HasParser(GamepadType family) => (family is
        GamepadType.PlayStation5 or
        GamepadType.SwitchPro or
        GamepadType.SteamController or
        GamepadType.SteamControllerTriton or
        GamepadType.SteamDeck
    );
    /// <summary>Whether an identity is a wireless receiver with one input collection per pairing slot, most of which can
    /// sit empty.</summary>
    /// <param name="vendorId">The vendor id.</param>
    /// <param name="productId">The product id.</param>
    /// <returns><see langword="true"/> for a multi-slot receiver.</returns>
    public static bool IsReceiver(ushort vendorId, ushort productId) => (
        (VendorValve == vendorId) &&
        (productId is ProductSteamControllerDongle or ProductTritonPuck or ProductTritonNereid)
    );
    /// <summary>Whether a HID collection is the one that carries a family's controller state. A controller can expose
    /// several collections (gamepad, audio, keyboard, mouse, receiver management), and only this one is opened.</summary>
    /// <param name="family">The controller's family.</param>
    /// <param name="usagePage">The collection's usage page.</param>
    /// <param name="usage">The collection's usage.</param>
    /// <returns><see langword="true"/> for the input collection.</returns>
    public static bool IsInputCollection(GamepadType family, ushort usagePage, ushort usage) {
        const ushort GenericDesktopPage = 0x01;
        const ushort JoystickUsage = 0x04;
        const ushort GamepadUsage = 0x05;

        return family switch {
            GamepadType.SteamController or GamepadType.SteamControllerTriton => ((usagePage == SteamControllerUsagePage) && (usage == SteamControllerUsage)),
            GamepadType.SteamDeck => ((usagePage == SteamDeckUsagePage) && (usage == SteamControllerUsage)),
            _ => ((usagePage == GenericDesktopPage) && (usage is GamepadUsage or JoystickUsage)),
        };
    }
    /// <summary>Returns whether a name is a declared, non-<see cref="GamepadType.Unknown"/> family, by exact
    /// (case-sensitive) member name.</summary>
    /// <param name="name">The candidate member name.</param>
    /// <remarks><see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)"/> alone would accept a numeric spelling
    /// (<c>"1"</c>, <c>"01"</c>, <c>"+1"</c>); requiring the parsed value's canonical name to round-trip back to the
    /// exact input admits only the declared member spellings.</remarks>
    public static bool IsKnownName(string name) => (
        Enum.TryParse<GamepadType>(
        ignoreCase: false,
        result: out var family,
        value: name
    ) &&
        (family != GamepadType.Unknown) &&
        (Enum.GetName(value: family) == name)
    );
}
