using Puck.Abstractions.Waiting;
using Puck.Commands;
using Puck.Input.Devices;
using Puck.Input.Hid;
using Puck.Input.Output;

namespace Puck.Input;

/// <summary>
/// Owns the set of connected controllers: it periodically rescans HID device interfaces (via an injected
/// <see cref="IHidDeviceSource"/>), opens supported controllers as they appear (hotplug), assigns each a stable
/// <see cref="InputDeviceId"/>, starts its I/O loop, prunes disconnected devices, exposes a per-frame
/// <see cref="Drain"/> for the command pipeline, and resolves a device's <see cref="IGamepadOutput"/> by id.
/// </summary>
/// <remarks>
/// The manager is platform-neutral. HID acquisition runs against the injected <see cref="IHidDeviceSource"/> (a
/// per-OS raw-HID transport). Transports the manager cannot run itself — notably the Windows-only XInput +
/// GameInput Xbox backend — are supplied as an <see cref="IGamepadAcquisitionSource"/> that owns its own thread
/// and publishes connections through the manager's registry.
/// </remarks>
public sealed class GamepadManager : IDisposable {
    private readonly Lock m_gate = new();
    private readonly HashSet<string> m_rejectedPaths = new(comparer: StringComparer.OrdinalIgnoreCase);
    private readonly List<IGamepadConnection> m_devices = [];
    private readonly List<IGamepadConnection> m_orderedDevices = [];

    private const ushort ProductDualSense = 0x0CE6;     // same over USB and Bluetooth
    private const ushort ProductDualSenseEdge = 0x0DF2;
    private const ushort ProductSteamControllerDongle = 0x1142;  // wireless receiver; up to four slots
    private const ushort ProductSteamControllerWired = 0x1102;
    private const ushort ProductSwitchPro = 0x2009;      // same over USB and Bluetooth
    // The 2026 "Triton" pad: wired, Bluetooth LE, the Proteus puck receiver (four slots) and the Nereid dongle.
    private const ushort ProductTritonBluetooth = 0x1303;
    private const ushort ProductTritonNereid = 0x1305;
    private const ushort ProductTritonPuck = 0x1304;
    private const ushort ProductTritonWired = 0x1302;
    private const ushort SteamControllerUsage = 0x0001;
    private const ushort VendorNintendo = 1406;
    private const ushort VendorSony = 1356;
    // The Steam Controller exposes its controller state on a vendor-defined HID collection (usage page 0xFF00,
    // usage 0x01), not a generic-desktop gamepad one, so it needs its own gate below. The receiver additionally
    // exposes a management collection (usage 0x02) that carries no controller input and must not be opened.
    private const ushort VendorUsagePage = 0xFF00;
    private const ushort VendorValve = 10462;          // 0x28DE

    private static readonly TimeSpan RescanInterval = TimeSpan.FromSeconds(value: 1.5);
    private static readonly WaitReason RescanStopReason = new(Subsystem: "input", WaitsFor: "the gamepad rescan loop to stop");

    private readonly IGamepadAcquisitionSource? m_acquisitionSource;
    private readonly IInputClock m_clock;
    private readonly Action<string>? m_diagnostics;
    private readonly IHidDeviceSource m_hidSource;
    private readonly Registry m_registry;

    private bool m_disposed;
    private CancellationTokenSource? m_rescanCancellation;
    private Task? m_rescanLoop;
    private bool m_started;

    /// <summary>Initializes a new instance of the <see cref="GamepadManager"/> class.</summary>
    /// <param name="hidSource">
    /// The HID transport used to enumerate and open controllers (e.g. the Windows transport in
    /// <c>Puck.Platform</c>). A transport with no support on the current OS simply finds no devices.
    /// </param>
    /// <param name="acquisitionSource">
    /// An optional non-HID acquisition backend that drives its own discovery and publishes connections through the
    /// manager (e.g. the Windows XInput + GameInput Xbox backend). Pass <see langword="null"/> for none.
    /// </param>
    /// <param name="diagnostics">
    /// An optional sink for human-readable lifecycle/diagnostic messages (device discovery, handshake, read
    /// errors). Useful for hardware bring-up; pass <see langword="null"/> to disable.
    /// </param>
    /// <param name="clock">
    /// The shared capture clock the HID I/O loops stamp each report's arrival from (sub-frame timing authority).
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="hidSource"/> or <paramref name="clock"/> is
    /// <see langword="null"/>.</exception>
    public GamepadManager(
        IHidDeviceSource hidSource,
        IInputClock clock,
        IGamepadAcquisitionSource? acquisitionSource = null,
        Action<string>? diagnostics = null
    ) {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(hidSource);

        m_acquisitionSource = acquisitionSource;
        m_clock = clock;
        m_diagnostics = diagnostics;
        m_hidSource = hidSource;
        m_registry = new Registry(owner: this);
    }

    private int AllocatePlayerSlotLocked() {
        // The lowest slot not held by a currently-connected device, so a disconnect frees its slot and a
        // reconnecting controller reclaims the lowest available one.
        var slot = 0;

        while (UsesSlotLocked(slot: slot)) {
            ++slot;
        }

        return slot;
    }
    private static IGamepadParser? CreateParser(IHidDevice hid) {
        // Xbox pads flow through the acquisition source, not here.
        if (
            (VendorNintendo == hid.VendorId) &&
            (ProductSwitchPro == hid.ProductId)
        ) {
            return new NintendoSwitchController(device: hid);
        }

        if (
            (VendorSony == hid.VendorId) &&
            (hid.ProductId is ProductDualSense or ProductDualSenseEdge)
        ) {
            return new DualSenseController(device: hid);
        }

        if (IsSteamControllerInputInterface(hid: hid)) {
            return new SteamController(device: hid);
        }

        if (IsSteamControllerTritonInputInterface(hid: hid)) {
            return new SteamControllerTriton(device: hid);
        }

        return null;
    }
    private List<HidDeviceInfo> EnumerateControllerInterfaces() {
        var result = new List<HidDeviceInfo>();

        // Filter to controller vendors from the parsed path before opening anything, so we never open the
        // system's keyboards/mice just to identify them.
        foreach (var info in m_hidSource.EnumerateInterfaces()) {
            if (IsKnownVendor(vendorId: info.VendorId)) {
                result.Add(item: info);
            }
        }

        return result;
    }
    // A multi-slot wireless receiver exposes one vendor input collection per pairing slot, most of which may sit
    // empty indefinitely. Those open DORMANT — no player slot, exempt from the streaming watchdog — and claim a
    // player slot only when a controller actually streams through them. Opening them eagerly instead makes every
    // empty slot flap forever (open → 5 s liveness fault → prune → reopen on the next rescan) while burning real
    // player slots on phantoms.
    private static bool IsDeferredActivationProduct(ushort vendorId, ushort productId) {
        return (
            (VendorValve == vendorId) &&
            (productId is ProductSteamControllerDongle or ProductTritonPuck or ProductTritonNereid)
        );
    }
    private static bool IsGamepadCollection(IHidDevice hid) {
        const ushort GenericDesktopPage = 0x01;
        const ushort JoystickUsage = 0x04;
        const ushort GamepadUsage = 0x05;

        return (
            (hid.UsagePage == GenericDesktopPage) &&
            ((hid.Usage == GamepadUsage) || (hid.Usage == JoystickUsage))
        );
    }
    private static bool IsKnownVendor(ushort vendorId) {
        return (vendorId is VendorSony or VendorNintendo or VendorValve);
    }
    // The Steam Controller's input arrives on a vendor-defined collection that the generic gamepad gate rejects;
    // accept it explicitly (a supported product's usage-0x01 vendor collection), and only it — the receiver's
    // usage-0x02 management collection and the lizard keyboard/mouse collections are correctly left out.
    private static bool IsSteamControllerInputInterface(IHidDevice hid) {
        return (
            (VendorValve == hid.VendorId) &&
            IsSupportedSteamController(productId: hid.ProductId) &&
            (VendorUsagePage == hid.UsagePage) &&
            (SteamControllerUsage == hid.Usage)
        );
    }
    // The 2026 "Triton" pad also arrives on the vendor input collection, but speaks a different control framing
    // (feature reports under report id 1) and a richer input report, so it has its own parser and gate.
    private static bool IsSteamControllerTritonInputInterface(IHidDevice hid) {
        return (
            (VendorValve == hid.VendorId) &&
            (hid.ProductId is ProductTritonWired or ProductTritonBluetooth or ProductTritonPuck or ProductTritonNereid) &&
            (VendorUsagePage == hid.UsagePage) &&
            (SteamControllerUsage == hid.Usage)
        );
    }
    private static bool IsSupportedSteamController(ushort productId) {
        return (productId is ProductSteamControllerWired or ProductSteamControllerDongle);
    }
    private bool IsTrackedLocked(string path) {
        foreach (var device in m_devices) {
            if (string.Equals(
                a: device.Key,
                b: path,
                comparisonType: StringComparison.OrdinalIgnoreCase
            )) {
                return true;
            }
        }

        return false;
    }
    private PreparedCandidate? PrepareCandidate(HidDeviceInfo candidate, out bool rejected) {
        rejected = false;

        IHidDevice? hid;

        try {
            hid = m_hidSource.Open(devicePath: candidate.Path);
        } catch {
            hid = null;
        }

        if (hid is null) {
            // Transient (e.g. another process briefly holds the handle) — retry on a later scan.
            return null;
        }

        // A controller can expose several HID top-level collections (gamepad, audio, vendor); only the
        // input-bearing one is opened. Standard pads use the generic-desktop gamepad/joystick collection;
        // the Steam Controller uses a vendor collection, gated separately. Reject the rest so they never
        // claim a player slot or a duplicate identity for the same physical device.
        if (
            !IsGamepadCollection(hid: hid) &&
            !IsSteamControllerInputInterface(hid: hid) &&
            !IsSteamControllerTritonInputInterface(hid: hid)
        ) {
            if (
                (VendorValve == candidate.VendorId) &&
                (VendorUsagePage == hid.UsagePage)
            ) {
                m_diagnostics?.Invoke($"[gamepad] Valve product=0x{candidate.ProductId:x4} vendor collection (usage 0x{hid.UsagePage:x4}/0x{hid.Usage:x4}) carries no controller input (management/secondary collection); skipping");
            } else {
                m_diagnostics?.Invoke($"[gamepad] vendor=0x{candidate.VendorId:x4} product=0x{candidate.ProductId:x4} skipped (usage 0x{hid.UsagePage:x2}/0x{hid.Usage:x2}, not a gamepad collection)");
            }

            hid.Dispose();
            rejected = true;

            return null;
        }

        var parser = CreateParser(hid: hid);

        if (parser is null) {
            m_diagnostics?.Invoke($"[gamepad] HID vendor=0x{candidate.VendorId:x4} product=0x{candidate.ProductId:x4} (no parser yet)");
            hid.Dispose();
            rejected = true;

            return null;
        }

        return new PreparedCandidate(
            deferActivation: IsDeferredActivationProduct(
                productId: candidate.ProductId,
                vendorId: candidate.VendorId
            ),
            hid: hid,
            parser: parser
        );
    }
    private void PrepareOrderedDevicesLocked() {
        m_orderedDevices.Clear();

        foreach (var device in m_devices) {
            if (
                !device.IsFaulted &&
                (device.PlayerIndex >= 0)
            ) {
                m_orderedDevices.Add(item: device);
            }
        }

        m_orderedDevices.Sort(comparison: static (left, right) => left.PlayerIndex.CompareTo(value: right.PlayerIndex));
    }
    // Removes faulted devices from the tracked set under the gate and hands them to the caller to Dispose AFTER
    // the gate is released (Dispose briefly joins a HID device's I/O loop, which must not block under the gate).
    private void PruneFaultedLocked(List<IGamepadConnection> disposed) {
        for (var index = (m_devices.Count - 1); (index >= 0); --index) {
            var device = m_devices[index];

            if (device.IsFaulted) {
                m_devices.RemoveAt(index: index);
                disposed.Add(item: device);
            }
        }
    }
    // A Bluetooth connection is held back while a USB connection to the same physical controller streams (a cable
    // plugged into a paired pad), so one controller counts once; it returns when the cable does.
    private bool IsShadowedLocked(GamepadDevice device) {
        if (
            (device.Transport != HidTransport.Bluetooth) ||
            (device.PhysicalId is not { } physicalId)
        ) {
            return false;
        }

        foreach (var connection in m_devices) {
            if (
                (connection is GamepadDevice other) &&
                !ReferenceEquals(objA: other, objB: device) &&
                !other.IsFaulted &&
                other.HasStream &&
                (other.Transport != HidTransport.Bluetooth) &&
                string.Equals(
                    a: other.PhysicalId,
                    b: physicalId,
                    comparisonType: StringComparison.OrdinalIgnoreCase
                )
            ) {
                return true;
            }
        }

        return false;
    }
    // Reconciles each HID device's player slot with whether it should hold one: a deferred-activation device (a
    // wireless-receiver slot) only while a controller streams through it, and any device only while no USB twin
    // shadows it. Runs under the gate, from both the rescan and the per-frame drain, so activation latency is one
    // frame, not one rescan. A device losing its slot drops its coalesced state, whose releases the capture path
    // already applies when the device leaves the drained set.
    private void ReconcileActivationLocked() {
        foreach (var connection in m_devices) {
            if (
                (connection is not GamepadDevice device) ||
                device.IsFaulted
            ) {
                continue;
            }

            var shadowed = IsShadowedLocked(device: device);
            var active = (
                !shadowed &&
                (!device.ActivateOnStream || device.HasStream)
            );

            if (
                active &&
                (device.PlayerIndex < 0)
            ) {
                device.AssignPlayerSlot(playerIndex: AllocatePlayerSlotLocked());
                m_diagnostics?.Invoke($"[gamepad] {device.Type} active as player {(device.PlayerIndex + 1)} ({device.DeviceId})");
            } else if (
                !active &&
                (device.PlayerIndex >= 0)
            ) {
                device.ReleasePlayerSlot();
                device.Coalescer.Reset();
                m_diagnostics?.Invoke((shadowed
                    ? $"[gamepad] {device.Type} Bluetooth connection held back while its USB connection streams ({device.DeviceId})"
                    : $"[gamepad] {device.Type} unpaired; player slot released ({device.DeviceId})"));
            }
        }
    }
    private void ReconcileRejectedLocked(List<HidDeviceInfo> candidates) {
        if (m_rejectedPaths.Count == 0) {
            return;
        }

        var present = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates) {
            _ = present.Add(item: candidate.Path);
        }

        _ = m_rejectedPaths.RemoveWhere(match: path => !present.Contains(item: path));
    }
    // Enumeration and device opening can enter the OS, so both run outside the manager gate. The gate protects
    // only set reconciliation, slot assignment, and publication of a fully prepared device.
    private void Rescan() {
        List<HidDeviceInfo> candidates;

        try {
            candidates = EnumerateControllerInterfaces();
        } catch (Exception exception) {
            m_diagnostics?.Invoke($"[gamepad] enumeration failed: {exception.GetType().Name}: {exception.Message}");

            return;
        }

        var faulted = new List<IGamepadConnection>();
        var unopened = new List<HidDeviceInfo>(capacity: candidates.Count);

        lock (m_gate) {
            if (m_disposed) {
                return;
            }

            // Forget rejected paths that have since unplugged so a re-plugged device is re-examined, and bound
            // the set's growth. Then prune faulted devices (disposed after the gate is released, below).
            ReconcileRejectedLocked(candidates: candidates);
            PruneFaultedLocked(disposed: faulted);
            ReconcileActivationLocked();

            foreach (var candidate in candidates) {
                // Skip devices we already track, and known-vendor devices we've already opened but can't drive
                // yet (e.g. a non-gamepad collection or an unsupported product), so we don't reopen them every scan.
                if (
                    IsTrackedLocked(path: candidate.Path) ||
                    m_rejectedPaths.Contains(item: candidate.Path)
                ) {
                    continue;
                }

                unopened.Add(item: candidate);
            }
        }

        foreach (var device in faulted) {
            device.Dispose();
        }

        foreach (var candidate in unopened) {
            var prepared = PrepareCandidate(
                candidate: candidate,
                rejected: out var rejected
            );

            if (prepared is null) {
                if (rejected) {
                    lock (m_gate) {
                        _ = m_rejectedPaths.Add(item: candidate.Path);
                    }
                }

                continue;
            }

            GamepadDevice? device = null;

            lock (m_gate) {
                if (
                    !m_disposed &&
                    !IsTrackedLocked(path: candidate.Path) &&
                    !m_rejectedPaths.Contains(item: candidate.Path)
                ) {
                    var playerIndex = (prepared.DeferActivation
                        ? -1
                        : AllocatePlayerSlotLocked()
                    );

                    device = new GamepadDevice(
                        activateOnStream: prepared.DeferActivation,
                        // Content-addressed from the device path: the same physical port yields the same id across
                        // reconnects (and restarts), so a controller that briefly drops keeps its identity, while
                        // two identical controllers on different ports stay distinct.
                        clock: m_clock,
                        deviceId: InputDeviceId.FromKey(key: candidate.Path),
                        diagnostics: m_diagnostics,
                        hid: prepared.Hid,
                        parser: prepared.Parser,
                        playerIndex: playerIndex
                    );
                    m_devices.Add(item: device);
                }
            }

            if (device is null) {
                prepared.Dispose();

                continue;
            }

            device.Start();
            m_diagnostics?.Invoke((prepared.DeferActivation
                ? $"[gamepad] opened {prepared.Parser.Type} receiver slot dormant ({candidate.Transport.ToString().ToLowerInvariant()} vendor=0x{candidate.VendorId:x4} product=0x{candidate.ProductId:x4}, {device.DeviceId}); a player slot is claimed when it streams"
                : $"[gamepad] opened {prepared.Parser.Type} as player {(device.PlayerIndex + 1)} ({candidate.Transport.ToString().ToLowerInvariant()} vendor=0x{candidate.VendorId:x4} product=0x{candidate.ProductId:x4}, {device.DeviceId})"));
        }
    }
    private async Task RescanLoopAsync(CancellationToken cancellationToken) {
        try {
            using var timer = new PeriodicTimer(period: RescanInterval);

            while (await timer.WaitForNextTickAsync(cancellationToken: cancellationToken)) {
                Rescan();
            }
        } catch (OperationCanceledException) {
            // Expected on disposal.
        }
    }
    private bool TryGetConnectionLocked(InputDeviceId deviceId, out IGamepadConnection connection) {
        foreach (var device in m_devices) {
            // Skip faulted entries so a stale duplicate cannot shadow the live device, and dormant receiver slots
            // because no controller is currently available behind them.
            if (
                (device.DeviceId == deviceId) &&
                !device.IsFaulted &&
                (device.PlayerIndex >= 0)
            ) {
                connection = device;

                return true;
            }
        }

        connection = null!;

        return false;
    }
    private bool TryGetValue<T>(InputDeviceId deviceId, Func<IGamepadConnection, T> selector, T missing, out T value) {
        lock (m_gate) {
            if (TryGetConnectionLocked(
                connection: out var connection,
                deviceId: deviceId
            )) {
                value = selector(arg: connection);

                return true;
            }
        }

        value = missing;

        return false;
    }
    private bool UsesSlotLocked(int slot) {
        foreach (var device in m_devices) {
            if (device.PlayerIndex == slot) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns a snapshot of the currently connected device identifiers.</summary>
    /// <returns>The ids of all connected devices at the time of the call.</returns>
    public IReadOnlyList<InputDeviceId> ConnectedDevices() {
        lock (m_gate) {
            var ids = new List<InputDeviceId>(capacity: m_devices.Count);

            PrepareOrderedDevicesLocked();

            foreach (var device in m_orderedDevices) {
                ids.Add(item: device.DeviceId);
            }

            return ids;
        }
    }
    /// <summary>Reads the family of the connected device that holds the lowest player slot, the one
    /// <see cref="ConnectedDevices"/> lists first, without building the list.</summary>
    /// <param name="type">The device's family, or <see cref="GamepadType.Unknown"/> when none is connected.</param>
    /// <returns><see langword="true"/> when a device is connected.</returns>
    public bool TryGetFirstType(out GamepadType type) {
        lock (m_gate) {
            IGamepadConnection? first = null;

            foreach (var device in m_devices) {
                if (
                    !device.IsFaulted &&
                    (device.PlayerIndex >= 0) &&
                    ((first is null) || (device.PlayerIndex < first.PlayerIndex))
                ) {
                    first = device;
                }
            }

            type = (first?.Type ?? GamepadType.Unknown);

            return (first is not null);
        }
    }
    /// <summary>Stops acquisition and releases the connected gamepad resources.</summary>
    public void Dispose() {
        IGamepadAcquisitionSource? acquisitionSource;
        CancellationTokenSource? cancellation;
        Task? loop;

        lock (m_gate) {
            if (m_disposed) {
                return;
            }

            m_disposed = true;
            acquisitionSource = m_acquisitionSource;
            cancellation = m_rescanCancellation;
            loop = m_rescanLoop;
        }

        // Stop the producers first — the rescan loop and the external acquisition source (which joins its own poll
        // thread and disposes any backend resources) — so no thread adds or removes connections while we tear the
        // set down. Then snapshot and dispose every connection (the manager owns connection lifetime; the source
        // leaves its still-connected ones tracked for disposal here). Each device's own loop blocks briefly on
        // teardown, so dispose outside the lock to avoid stalling a concurrent frame-thread Drain.
        cancellation?.Cancel();

        // Bounded: a wedged rescan (e.g. an enumeration stuck in the OS) must not hang shutdown. A deadline wait through
        // the door, under which a loop fault counts as stopped; nothing is actionable at teardown.
        if ((loop is not null) && (HostWaits.Wait(deadline: WaitDeadline.Synchronous(budget: TimeSpan.FromMilliseconds(value: 500)), reason: in RescanStopReason, task: loop) == WaitOutcome.DeadlinePassed)) {
            m_diagnostics?.Invoke("[gamepad] rescan loop did not stop within its teardown bound; continuing shutdown");
        }

        acquisitionSource?.Dispose();

        List<IGamepadConnection> devices;

        lock (m_gate) {
            devices = [.. m_devices];

            m_devices.Clear();
        }

        foreach (var device in devices) {
            device.Dispose();
        }

        cancellation?.Dispose();
    }
    /// <summary>
    /// Collects each connected device's coalesced contribution for this frame into <paramref name="buffer"/>
    /// (cleared first). Call once per frame from the command pipeline.
    /// </summary>
    /// <param name="buffer">The reusable buffer that receives one entry per device with pending data.</param>
    /// <exception cref="ArgumentNullException"><paramref name="buffer"/> is <see langword="null"/>.</exception>
    public void Drain(List<GamepadDrain> buffer) {
        ArgumentNullException.ThrowIfNull(buffer);

        buffer.Clear();

        List<IGamepadConnection>? faulted = null;

        lock (m_gate) {
            // Promote a receiver slot that just started streaming (and demote one whose pad left) before folding
            // contributions, so its very first drained data already carries a player identity.
            ReconcileActivationLocked();

            for (var index = (m_devices.Count - 1); (index >= 0); --index) {
                var device = m_devices[index];

                // Prune disconnected/faulted devices promptly (between rescans) so they stop replaying stale
                // state, but Dispose them AFTER releasing the gate: a HID device's Dispose briefly joins its I/O
                // loop, and blocking that join under the global gate would serialize the rescan and acquisition.
                if (device.IsFaulted) {
                    m_devices.RemoveAt(index: index);
                    (faulted ??= []).Add(item: device);

                }
            }

            PrepareOrderedDevicesLocked();

            foreach (var device in m_orderedDevices) {
                if (device.Coalescer.Drain(
                    gyro: out var gyro,
                    latest: out var latest,
                    pressEdges: out var pressEdges,
                    pressed: out var pressed,
                    released: out var released
                )) {
                    buffer.Add(item: new GamepadDrain(
                        DeviceId: device.DeviceId,
                        Gyro: gyro,
                        Latest: latest,
                        PressEdges: pressEdges,
                        Pressed: pressed,
                        Released: released
                    ));
                }
            }
        }

        if (faulted is not null) {
            foreach (var device in faulted) {
                device.Dispose();
            }
        }
    }
    /// <summary>
    /// Performs an initial scan for connected controllers, starts the background rescan loop that picks up
    /// hotplugged devices, and starts the optional acquisition source. Idempotent.
    /// </summary>
    [OffPool(reason: OffPoolReason.DedicatedThread)]
    public void Start() {
        lock (m_gate) {
            if (
                m_started ||
                m_disposed
            ) {
                return;
            }

            m_started = true;
        }

        Rescan();

        var cancellation = new CancellationTokenSource();

        lock (m_gate) {
            if (m_disposed) {
                cancellation.Dispose();

                return;
            }

            m_rescanCancellation = cancellation;
            m_rescanLoop = Task.Run(function: () => RescanLoopAsync(cancellationToken: cancellation.Token));

            // The acquisition source owns its own thread; starting it here (under the gate, after the disposed
            // check) mirrors how the HID rescan loop is launched and keeps start/stop ordering simple.
            m_acquisitionSource?.Start(registry: m_registry);
        }
    }
    /// <summary>Resolves the input capabilities (gyro, analog triggers) of a connected device.</summary>
    /// <param name="deviceId">The device to resolve.</param>
    /// <param name="capabilities">The device's input capabilities when found.</param>
    /// <returns><see langword="true"/> if a matching connected device exists; otherwise <see langword="false"/>.</returns>
    public bool TryGetInputCapabilities(InputDeviceId deviceId, out GamepadInputCapabilities capabilities) =>
        TryGetValue(
            deviceId: deviceId,
            missing: GamepadInputCapabilities.None,
            selector: static connection => connection.InputCapabilities,
            value: out capabilities
        );
    /// <summary>Resolves the output (haptics/indicator) handle for a connected device.</summary>
    /// <param name="deviceId">The device to resolve.</param>
    /// <param name="output">The device's output handle when found.</param>
    /// <returns><see langword="true"/> if a matching connected device exists; otherwise <see langword="false"/>.</returns>
    public bool TryGetOutput(InputDeviceId deviceId, out IGamepadOutput output) =>
        TryGetValue(
            deviceId: deviceId,
            missing: null!,
            selector: static connection => connection.Output,
            value: out output
        );
    /// <summary>Resolves the accessories plugged into a connected device, as it last reported them.</summary>
    /// <param name="deviceId">The device to resolve.</param>
    /// <param name="accessories">The device's plugged-in accessories when found.</param>
    /// <returns><see langword="true"/> if a matching connected device exists; otherwise <see langword="false"/>.</returns>
    public bool TryGetAccessories(InputDeviceId deviceId, out GamepadAccessories accessories) =>
        TryGetValue(
            deviceId: deviceId,
            missing: GamepadAccessories.None,
            selector: static connection => connection.Coalescer.Latest.Accessories,
            value: out accessories
        );
    /// <summary>Resolves the power source and battery charge a connected device last reported.</summary>
    /// <param name="deviceId">The device to resolve.</param>
    /// <param name="power">The device's latest power report when found; <see cref="GamepadPower.Unknown"/> before its
    /// first report or on a family that reports none.</param>
    /// <returns><see langword="true"/> if a matching connected device exists; otherwise <see langword="false"/>.</returns>
    public bool TryGetPower(InputDeviceId deviceId, out GamepadPower power) =>
        TryGetValue(
            deviceId: deviceId,
            missing: GamepadPower.Unknown,
            selector: static connection => connection.Coalescer.Latest.Power,
            value: out power
        );
    /// <summary>Resolves the zero-based player slot of a connected device (drives its indicator color).</summary>
    /// <param name="deviceId">The device to resolve.</param>
    /// <param name="playerIndex">The device's player slot when found.</param>
    /// <returns><see langword="true"/> if a matching connected device exists; otherwise <see langword="false"/>.</returns>
    public bool TryGetPlayerIndex(InputDeviceId deviceId, out int playerIndex) =>
        TryGetValue(
            deviceId: deviceId,
            missing: 0,
            selector: static connection => connection.PlayerIndex,
            value: out playerIndex
        );
    /// <summary>Resolves the controller family of a connected device (drives per-family UI glyphs).</summary>
    /// <param name="deviceId">The device to resolve.</param>
    /// <param name="type">The device's controller family when found.</param>
    /// <returns><see langword="true"/> if a matching connected device exists; otherwise <see langword="false"/>.</returns>
    public bool TryGetType(InputDeviceId deviceId, out GamepadType type) =>
        TryGetValue(
            deviceId: deviceId,
            missing: GamepadType.Unknown,
            selector: static connection => connection.Type,
            value: out type
        );

    // The surface handed to an acquisition source: it allocates a player slot, builds the connection, and tracks
    // it atomically under the gate, mirroring how the HID rescan opens and registers a device.
    private sealed class Registry : IGamepadConnectionRegistry {
        private readonly GamepadManager m_owner;

        public Registry(GamepadManager owner) {
            m_owner = owner;
        }

        public IGamepadConnection Register(Func<int, IGamepadConnection> connectionFactory) {
            ArgumentNullException.ThrowIfNull(connectionFactory);

            IGamepadConnection connection;

            lock (m_owner.m_gate) {
                // A source whose poll thread outlived the manager's teardown must not strand a connection in a set
                // nobody will dispose.
                ObjectDisposedException.ThrowIf(
                    condition: m_owner.m_disposed,
                    instance: m_owner
                );

                var playerIndex = m_owner.AllocatePlayerSlotLocked();

                connection = connectionFactory(arg: playerIndex);
                m_owner.m_devices.Add(item: connection);
            }

            m_owner.m_diagnostics?.Invoke($"[gamepad] opened {connection.Type} as player {(connection.PlayerIndex + 1)} ({connection.DeviceId})");

            return connection;
        }
        public void Unregister(IGamepadConnection connection) {
            ArgumentNullException.ThrowIfNull(connection);

            lock (m_owner.m_gate) {
                _ = m_owner.m_devices.Remove(item: connection);
            }

            m_owner.m_diagnostics?.Invoke($"[gamepad] device removed ({connection.DeviceId})");
        }
    }
    private sealed class PreparedCandidate(bool deferActivation, IHidDevice hid, IGamepadParser parser) : IDisposable {
        public bool DeferActivation { get; } = deferActivation;
        public IHidDevice Hid { get; } = hid;
        public IGamepadParser Parser { get; } = parser;

        public void Dispose() {
            try {
                (Parser as IDisposable)?.Dispose();
            } finally {
                Hid.Dispose();
            }
        }
    }
}
