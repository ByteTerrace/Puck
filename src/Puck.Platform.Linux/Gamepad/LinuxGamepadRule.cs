using Puck.Input.Devices;
using Puck.Input.Hid;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>A controller the engine reads through its own HID parser.</summary>
/// <param name="Node">The node.</param>
/// <param name="Collection">The collection that carries the controller's state.</param>
/// <param name="Scope">What the engine may write to it.</param>
/// <param name="IdentityKey">The key that names the controller across reconnects.</param>
internal sealed record NativeGamepad(LinuxHidNode Node, int Collection, HidWriteScope Scope, string IdentityKey);
/// <summary>A controller the engine reads through the kernel's gamepad driver, or one Steam passes on.</summary>
/// <param name="Node">The node.</param>
/// <param name="Family">The family of the real controller.</param>
/// <param name="Name">What to call the controller.</param>
/// <param name="MayWrite">Whether the engine may send it rumble.</param>
/// <param name="SendsFaceButtonsByLabel">Whether the face buttons arrive by a Nintendo label rather than place.</param>
/// <param name="IdentityKey">The key that names the controller across reconnects.</param>
/// <param name="Battery">The kernel's battery for the real controller, or <see langword="null"/>.</param>
/// <param name="Motion">The Steam Deck node whose motion sensors are read beside Steam's virtual pad, or
/// <see langword="null"/>.</param>
internal sealed record EventGamepad(
    LinuxEventNode Node,
    GamepadType Family,
    string Name,
    bool MayWrite,
    bool SendsFaceButtonsByLabel,
    string IdentityKey,
    string? Battery,
    NativeGamepad? Motion
);
/// <summary>Which node each controller is read from, and what is said about the rest.</summary>
/// <param name="Native">The controllers the engine's own parsers read.</param>
/// <param name="Events">The controllers read through evdev.</param>
/// <param name="Notices">The controllers that do not work, or not fully.</param>
/// <param name="Withheld">The controllers Steam reads for the game, each with what stands in for it. They work, so they are
/// logged rather than listed.</param>
internal sealed record LinuxGamepadPlan(
    IReadOnlyList<NativeGamepad> Native,
    IReadOnlyList<EventGamepad> Events,
    IReadOnlyList<GamepadNotice> Notices,
    IReadOnlyList<GamepadNotice> Withheld
) {
    /// <summary>The plan before anything was scanned.</summary>
    public static LinuxGamepadPlan Empty { get; } = new(Events: [], Native: [], Notices: [], Withheld: []);
}

/// <summary>
/// The one rule that gives each controller one path. Linux shows a controller as a <c>hidraw</c> node, an evdev node, and,
/// when Steam manages it, as Steam's virtual pad too; both Linux sources read what this decides, so one controller is one
/// pad.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item><description>A Steam virtual pad is a controller when Steam started the game and allows it
/// (<c>SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD</c>) and Steam's file says which real controller is behind it. Steam
/// leaves a pad it no longer feeds in place, and that one is not in the file. Otherwise it is nothing, since the
/// controller behind it is read directly.</description></item>
/// <item><description>A real controller behind an active virtual pad or withheld by <c>SDL_GAMECONTROLLER_IGNORE_DEVICES</c>
/// and <c>_EXCEPT</c> is not read, except a Steam Deck's motion sensors. When the player turned Steam Input off for the game,
/// Steam still asks and no longer passes anything on, so neither this nor the first rule applies.</description></item>
/// <item><description>Any other real controller is read by the engine's own parser when it has one and may open the node,
/// and through the kernel's driver when not.</description></item>
/// <item><description>The engine writes to a real controller it reads, unless Steam is managing it: Steam did not start
/// the game, and its file names the controller behind a virtual pad that exists now. A Steam Deck then takes the two
/// writes <see cref="SteamSharedWrites"/> names and any other controller takes none. A parser that cannot start without
/// writing gives way to the kernel's driver.</description></item>
/// <item><description>A controller on a cable and on Bluetooth at once is the one on the cable.</description></item>
/// </list>
/// </remarks>
internal static class LinuxGamepadRule {
    private const string NoAccess = "this user may not open it; install your distribution's udev rules for controllers (often the package steam-devices) and reconnect it";

    /// <summary>Decides every controller's path.</summary>
    /// <param name="scan">The nodes.</param>
    /// <param name="steam">What Steam told this process.</param>
    /// <param name="listing">The controllers behind Steam's virtual pads, by slot.</param>
    /// <returns>The plan.</returns>
    public static LinuxGamepadPlan Decide(LinuxGamepadScan scan, SteamInputEnvironment steam, IReadOnlyDictionary<int, SteamPad> listing) {
        var decision = new Decision(listing: listing, scan: scan, steam: steam);

        decision.AddVirtualPads();
        decision.AddControllers();
        decision.DropBluetoothTwins();

        return decision.ToPlan();
    }

    // A Switch Pro streams nothing the parser reads until a handshake of output reports, so without write access it is the
    // kernel driver's.
    private static bool CanObserve(GamepadType family) => (family != GamepadType.SwitchPro);
    private static bool IsAddress(string unique) => (unique is { Length: 17 } && (unique[2] == ':'));
    // A controller's own address names it on any port and link. A serial number does too but for a receiver, which gives
    // one to every slot, so it and a port keep their interface.
    private static string IdentityOf(LinuxDeviceKey device, ushort vendorId, ushort productId, string unique, string physical) => (IsAddress(unique: unique)
        ? $"linux:{vendorId:x4}:{productId:x4}:{unique.ToLowerInvariant()}"
        : $"linux:{vendorId:x4}:{productId:x4}:{((unique.Length > 0) ? unique : ((physical.Length > 0) ? physical : device.Path))}:{device.Interface}"
    );

    private sealed class Decision(LinuxGamepadScan scan, SteamInputEnvironment steam, IReadOnlyDictionary<int, SteamPad> listing) {
        private readonly List<EventGamepad> m_events = [];
        private readonly List<NativeGamepad> m_native = [];
        private readonly List<GamepadNotice> m_notices = [];
        private readonly List<GamepadNotice> m_withheld = [];

        // A receiver says the same thing of each of its slots.
        public LinuxGamepadPlan ToPlan() => new(Events: m_events, Native: m_native, Notices: [.. m_notices.Distinct()], Withheld: [.. m_withheld.Distinct()]);

        public void AddVirtualPads() {
            foreach (var node in scan.Events) {
                if (!node.IsSteamVirtualPad || !node.IsGamepad) {
                    continue;
                }

                var pad = listing.GetValueOrDefault(key: node.SteamSlot);

                if (!steam.AllowsVirtualPads) {
                    m_withheld.Add(item: new GamepadNotice(
                        Controller: node.Name,
                        Reason: (steam.IsLaunched
                            ? "is Steam's, and Steam Input is off for this game, so the controller behind it is read directly"
                            : "is Steam's, and Steam did not start this game, so the controller behind it is read directly"
                        )
                    ));
                } else if ((listing.Count > 0) && (pad is null)) {
                    m_withheld.Add(item: new GamepadNotice(
                        Controller: node.Name,
                        Reason: "is Steam's, and Steam names no controller behind it"
                    ));
                } else if (!node.Access.HasFlag(flag: NodeAccess.Read)) {
                    m_notices.Add(item: new GamepadNotice(Controller: node.Name, Reason: $"is not read: {NoAccess}"));
                } else {
                    AddVirtualPad(node: node, pad: pad);
                }
            }
        }
        public void AddControllers() {
            var devices = new HashSet<LinuxDeviceKey>();

            foreach (var node in scan.Hid) {
                if (devices.Add(item: node.Device)) {
                    AddController(device: node.Device);
                }
            }

            foreach (var node in scan.Events) {
                if (!node.IsSteamVirtualPad && devices.Add(item: node.Device)) {
                    AddController(device: node.Device);
                }
            }
        }
        // Two native connections settle it by which streams (GamepadManager). When either is evdev only the directory
        // can see the address on both links.
        public void DropBluetoothTwins() {
            var cables = new HashSet<(ushort Vendor, string Address)>();

            foreach (var pad in m_events) {
                AddCable(pad.Node.Transport, pad.Node.VendorId, pad.Node.Unique);
            }

            m_native.RemoveAll(match: pad => IsTwin(pad.Node.Transport, pad.Node.VendorId, pad.Node.Unique, pad.Node.Name));

            foreach (var pad in m_native) {
                AddCable(pad.Node.Transport, pad.Node.VendorId, pad.Node.Unique);
            }

            m_events.RemoveAll(match: pad => IsTwin(pad.Node.Transport, pad.Node.VendorId, pad.Node.Unique, pad.Name));

            void AddCable(HidTransport transport, ushort vendor, string address) {
                if ((transport == HidTransport.Usb) && IsAddress(unique: address)) {
                    _ = cables.Add(item: (vendor, address.ToLowerInvariant()));
                }
            }
            bool IsTwin(HidTransport transport, ushort vendor, string address, string name) {
                if ((transport != HidTransport.Bluetooth) || !cables.Contains(item: (vendor, address.ToLowerInvariant()))) {
                    return false;
                }

                m_withheld.Add(item: new GamepadNotice(Controller: name, Reason: "is held back over Bluetooth while its cable is plugged in"));

                return true;
            }
        }

        private void AddVirtualPad(LinuxEventNode node, SteamPad? pad) {
            var family = (pad?.Family ?? GamepadType.XboxOne);
            var motion = ((family == GamepadType.SteamDeck) ? FindDeckMotion() : null);
            var name = ((family != GamepadType.Unknown)
                ? family.ToString()
                : ((pad!.Name is { Length: > 0 } and not ['#', ..]) ? pad.Name : node.Name)
            );
            var real = FindController(pad: pad);

            m_events.Add(item: new EventGamepad(
                Battery: ((real is { } device) ? FindBattery(device: device) : null),
                Family: family,
                IdentityKey: ((pad is { Handle: > 0UL }) ? $"steam:{pad.Handle:x16}" : $"steam:slot{node.SteamSlot}"),
                MayWrite: true,
                Motion: motion,
                Name: name,
                Node: node,
                SendsFaceButtonsByLabel: (pad?.SendsFaceButtonsByLabel ?? false)
            ));

            if (node.OffersRumble && !node.Access.HasFlag(flag: NodeAccess.Write)) {
                m_notices.Add(item: new GamepadNotice(Controller: name, Reason: "has no rumble: this user may read Steam's virtual pad but not write it"));
            }

            if (
                (family == GamepadType.SteamDeck) &&
                (motion is null)
            ) {
                m_notices.Add(item: new GamepadNotice(Controller: name, Reason: "has no gyro, accelerometer or trackpad haptics: this user may not open the Deck's own controller beside Steam"));
            } else if (motion is { Scope: HidWriteScope.None }) {
                m_notices.Add(item: new GamepadNotice(Controller: name, Reason: $"has no trackpad haptics, and no gyro while Steam keeps it off: this user may read {motion.Node.Path} but not write it"));
            }
        }
        private void AddController(LinuxDeviceKey device) {
            var hid = scan.Hid.FirstOrDefault(predicate: node => ((node.Device == device) && GamepadFamilyCatalog.HasParser(family: node.Family) && (node.FindInputCollection() >= 0)));
            var gamepad = scan.Events.FirstOrDefault(predicate: node => ((node.Device == device) && node.IsGamepad));

            if ((hid is null) && (gamepad is null)) {
                if (scan.Events.FirstOrDefault(predicate: node => ((node.Device == device) && node.IsJoystick)) is { } joystick) {
                    m_notices.Add(item: new GamepadNotice(Controller: joystick.Name, Reason: "is not read: its driver numbers its buttons without saying which is which, so there is no layout to bind"));
                }

                return;
            }

            var vendorId = (hid?.VendorId ?? gamepad!.VendorId);
            var productId = (hid?.ProductId ?? gamepad!.ProductId);
            var family = GamepadFamilyCatalog.Classify(productId: productId, vendorId: vendorId);
            var name = ((family != GamepadType.Unknown) ? family.ToString() : (gamepad?.Name ?? hid!.Name));

            // A live listing can be newer than the launch-time filter. Never acquire its controller a second time
            // (or grant a native parser full write access to the motion link).
            var behindPad = IsBehindVirtualPad(productId: productId, vendorId: vendorId);

            if ((steam.AllowsVirtualPads && behindPad) || steam.Withholds(productId: productId, vendorId: vendorId)) {
                Withhold(behindPad: behindPad, name: name, productId: productId, vendorId: vendorId);

                return;
            }

            var isManaged = (!steam.IsLaunched && behindPad);
            var identity = IdentityOf(
                device: device,
                physical: ((hid?.Physical is { Length: > 0 } port) ? port : (gamepad?.Physical ?? string.Empty)),
                productId: productId,
                unique: ((hid?.Unique is { Length: > 0 } serial) ? serial : (gamepad?.Unique ?? string.Empty)),
                vendorId: vendorId
            );

            if (hid is not null) {
                var scope = (hid.Access.HasFlag(flag: NodeAccess.Write)
                    ? (isManaged
                        ? ((family == GamepadType.SteamDeck) ? HidWriteScope.SteamShared : HidWriteScope.None)
                        : HidWriteScope.All
                    )
                    : HidWriteScope.None
                );

                if (
                    hid.Access.HasFlag(flag: NodeAccess.Read) &&
                    ((scope == HidWriteScope.All) || CanObserve(family: family))
                ) {
                    m_native.Add(item: new NativeGamepad(
                        Collection: hid.FindInputCollection(),
                        IdentityKey: identity,
                        Node: hid,
                        Scope: scope
                    ));

                    if (scope != HidWriteScope.All) {
                        m_notices.Add(item: new GamepadNotice(Controller: name, Reason: (isManaged
                            ? "has no rumble or lights: Steam is managing it, and also sends its own desktop keys and mouse for it; start the game from Steam, or close Steam, for the whole controller"
                            : $"has no rumble or lights: this user may read {hid.Path} but not write it"
                        )));
                    }

                    return;
                }
            }

            if ((gamepad is null) || !gamepad.Access.HasFlag(flag: NodeAccess.Read)) {
                m_notices.Add(item: new GamepadNotice(Controller: name, Reason: ((isManaged && (hid is not null) && hid.Access.HasFlag(flag: NodeAccess.Read))
                    ? "is not read: it needs a handshake, and Steam is managing it; start the game from Steam, or close Steam"
                    : $"is not read: {NoAccess}"
                )));

                return;
            }

            m_events.Add(item: new EventGamepad(
                Battery: FindBattery(device: device),
                Family: family,
                IdentityKey: identity,
                MayWrite: !isManaged,
                Motion: null,
                Name: name,
                Node: gamepad,
                SendsFaceButtonsByLabel: false
            ));

            if (isManaged) {
                m_notices.Add(item: new GamepadNotice(Controller: name, Reason: "has no rumble: Steam is managing it; start the game from Steam, or close Steam"));
            } else if (gamepad.OffersRumble && !gamepad.Access.HasFlag(flag: NodeAccess.Write)) {
                m_notices.Add(item: new GamepadNotice(Controller: name, Reason: $"has no rumble: this user may read {gamepad.Path} but not write it"));
            }

            if ((hid is not null) && !isManaged) {
                m_notices.Add(item: new GamepadNotice(Controller: name, Reason: $"has no motion, touch or lights, only what the kernel's driver reports: {NoAccess}"));
            }
        }
        private void Withhold(bool behindPad, string name, ushort vendorId, ushort productId) {
            if (!steam.AllowsVirtualPads) {
                m_notices.Add(item: new GamepadNotice(Controller: name, Reason: $"is not read: SDL_GAMECONTROLLER_IGNORE_DEVICES or _EXCEPT withholds {vendorId:x4}:{productId:x4}, and SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD allows no Steam pad in its place"));
            } else if (behindPad) {
                m_withheld.Add(item: new GamepadNotice(Controller: name, Reason: "is read by Steam, which passes it on through its virtual pad"));
            } else {
                // Steam withholds every controller it supports and gives one a pad when it first speaks.
                m_notices.Add(item: new GamepadNotice(Controller: name, Reason: "is not read: Steam reads it for games and has made no pad for it yet; press a button on it, and if that does nothing turn Steam Input on for it in Steam's controller settings"));
            }
        }
        // Steam makes a virtual pad for every controller it manages and keeps both as long as it runs, so a listed
        // controller whose pad exists is in its hands now. Its file outlives it; the pads do not. Without the file, Steam
        // is taken to hold its own controllers, which it always does. One of those can be listed by the product id of
        // another of its links, so its family is enough.
        private bool IsBehindVirtualPad(ushort vendorId, ushort productId) => scan.Events.Any(predicate: node => (
            node.IsSteamVirtualPad &&
            ((listing.Count == 0)
                ? (vendorId == GamepadFamilyCatalog.VendorValve)
                : (
                    listing.TryGetValue(key: node.SteamSlot, value: out var pad) &&
                    (pad.VendorId == vendorId) &&
                    ((pad.ProductId == productId) || (
                        (vendorId == GamepadFamilyCatalog.VendorValve) && (pad.Family != GamepadType.Unknown) &&
                        (pad.Family == GamepadFamilyCatalog.Classify(productId: productId, vendorId: vendorId))
                    ))
                )
            )
        ));
        private string? FindBattery(LinuxDeviceKey device) => scan.Power.FirstOrDefault(predicate: node => (node.Device == device))?.Path;
        // The one device that can be behind a listed pad: two identical controllers cannot be told apart, so neither is.
        private LinuxDeviceKey? FindController(SteamPad? pad) {
            if (pad is null) {
                return null;
            }

            var devices = scan.Events
                .Where(predicate: node => (node.IsGamepad && (node.VendorId == pad.VendorId) && (node.ProductId == pad.ProductId)))
                .Select(selector: static node => node.Device)
                .Distinct()
                .ToArray();

            return ((devices.Length == 1) ? devices[0] : null);
        }
        private NativeGamepad? FindDeckMotion() {
            var node = scan.Hid.FirstOrDefault(predicate: static node => (
                (node.Family == GamepadType.SteamDeck) &&
                node.Access.HasFlag(flag: NodeAccess.Read) &&
                (node.FindInputCollection() >= 0)
            ));

            return ((node is null)
                ? null
                : new NativeGamepad(
                    Collection: node.FindInputCollection(),
                    IdentityKey: string.Empty,
                    Node: node,
                    Scope: (node.Access.HasFlag(flag: NodeAccess.Write) ? HidWriteScope.SteamShared : HidWriteScope.None)
                )
            );
        }
    }
}
