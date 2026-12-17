using System.Numerics;
using Puck.Commands;

namespace Puck.Input.Output;

/// <summary>
/// The <see cref="IGamepadOutput"/> facade for one device. Every method validates the capability and the
/// device's liveness, then enqueues a <see cref="GamepadOutputCommand"/> for the device's I/O loop to write —
/// it never touches the native handle directly, so callers on any thread are safe.
/// </summary>
public sealed class GamepadOutput : IGamepadOutput {
    private const int Accepting = 1;
    private const int Killed = 2;
    private const int Suspended = 0;

    private readonly Lock m_gate = new();
    private readonly GamepadOutputQueue m_queue;

    private GamepadOutputCapabilities m_capabilities;
    private int m_state;
    private TrackpadHapticKinds m_trackpadHaptics;

    /// <summary>Initializes output control for one connected gamepad.</summary>
    /// <param name="deviceId">The device that receives output commands.</param>
    /// <param name="capabilities">The output effects supported by the device.</param>
    /// <param name="queue">The device I/O loop's bounded command queue.</param>
    /// <param name="accepting">Whether the output begins ready to accept requests.</param>
    /// <param name="trackpadHaptics">The trackpad haptic forms the device plays.</param>
    /// <exception cref="ArgumentNullException"><paramref name="queue"/> is <see langword="null"/>.</exception>
    public GamepadOutput(
        InputDeviceId deviceId,
        GamepadOutputCapabilities capabilities,
        GamepadOutputQueue queue,
        bool accepting = true,
        TrackpadHapticKinds trackpadHaptics = TrackpadHapticKinds.None
    ) {
        ArgumentNullException.ThrowIfNull(queue);

        m_capabilities = capabilities;
        m_trackpadHaptics = trackpadHaptics;
        DeviceId = deviceId;
        m_queue = queue;
        m_state = (accepting
            ? Accepting
            : Suspended
        );
    }

    /// <inheritdoc />
    public GamepadOutputCapabilities Capabilities {
        get {
            lock (m_gate) {
                return m_capabilities;
            }
        }
    }
    /// <inheritdoc />
    public InputDeviceId DeviceId { get; }
    /// <inheritdoc />
    public TrackpadHapticKinds TrackpadHaptics {
        get {
            lock (m_gate) {
                return m_trackpadHaptics;
            }
        }
    }

    /// <summary>Updates the trackpad haptic forms this device plays when its motion link arrives or leaves.</summary>
    /// <param name="trackpadHaptics">The trackpad haptic forms now available.</param>
    public void SetTrackpadHaptics(TrackpadHapticKinds trackpadHaptics) {
        lock (m_gate) {
            m_trackpadHaptics = trackpadHaptics;
            m_capabilities = ((trackpadHaptics == TrackpadHapticKinds.None)
                ? (m_capabilities & ~GamepadOutputCapabilities.TrackpadHaptics)
                : (m_capabilities | GamepadOutputCapabilities.TrackpadHaptics)
            );
        }
    }
    /// <summary>Resumes output after a wireless receiver slot begins streaming again.</summary>
    public void Resume() {
        lock (m_gate) {
            if (m_state == Suspended) {
                m_state = Accepting;
            }
        }
    }
    /// <summary>Temporarily rejects and clears output while a wireless receiver slot is empty.</summary>
    public void Suspend() {
        lock (m_gate) {
            if (m_state == Accepting) {
                m_state = Suspended;
            }

            m_queue.Clear();
        }
    }

    private bool TryEnqueue(GamepadOutputCapabilities required, in GamepadOutputCommand command) {
        lock (m_gate) {
            if (
                (m_state != Accepting) ||
                !m_capabilities.HasFlag(flag: required)
            ) {
                return false;
            }

            return m_queue.TryEnqueue(command: in command);
        }
    }

    /// <summary>Marks the handle dead after the device disconnects; further requests are rejected.</summary>
    public void Kill() {
        lock (m_gate) {
            m_state = Killed;
            m_queue.Clear();
        }
    }
    /// <inheritdoc />
    public bool Rumble(in RumbleEffect effect) {
        return TryEnqueue(
            command: new GamepadOutputCommand(
                Kind: GamepadOutputKind.Rumble,
                Led: default,
                Raw: null,
                Rumble: effect,
                TriggerRumble: default
            ),
            required: GamepadOutputCapabilities.Rumble
        );
    }
    /// <inheritdoc />
    public bool PlayTrackpadHaptic(in TrackpadHapticEffect effect) {
        // One form per haptic: a combined Kind names no single report.
        if (1 != BitOperations.PopCount(value: ((uint)effect.Kind))) {
            return false;
        }

        lock (m_gate) {
            if (
                (m_state != Accepting) ||
                !m_capabilities.HasFlag(flag: GamepadOutputCapabilities.TrackpadHaptics) ||
                ((m_trackpadHaptics & effect.Kind) != effect.Kind)
            ) {
                return false;
            }

            return m_queue.TryEnqueue(command: new GamepadOutputCommand(
                Kind: GamepadOutputKind.TrackpadHaptic,
                Led: default,
                Raw: null,
                Rumble: default,
                TrackpadHaptic: effect,
                TriggerRumble: default
            ));
        }
    }
    /// <inheritdoc />
    public bool RumbleHd(in HdRumbleEffect effect) {
        lock (m_gate) {
            var required = (m_capabilities.HasFlag(flag: GamepadOutputCapabilities.HdRumble)
                ? GamepadOutputCapabilities.HdRumble
                : GamepadOutputCapabilities.Rumble);

            if (
                (m_state != Accepting) ||
                !m_capabilities.HasFlag(flag: required)
            ) {
                return false;
            }

            return m_queue.TryEnqueue(command: new GamepadOutputCommand(
                HdRumble: effect,
                Kind: GamepadOutputKind.HdRumble,
                Led: default,
                Raw: null,
                Rumble: default,
                TriggerRumble: default
            ));
        }
    }
    /// <inheritdoc />
    public bool RumbleTriggers(in TriggerRumbleEffect effect) {
        return TryEnqueue(
            command: new GamepadOutputCommand(
                Kind: GamepadOutputKind.TriggerRumble,
                Led: default,
                Raw: null,
                Rumble: default,
                TriggerRumble: effect
            ),
            required: GamepadOutputCapabilities.TriggerRumble
        );
    }
    /// <inheritdoc />
    public bool SendEffect(ReadOnlySpan<byte> data) {
        return TryEnqueue(
            command: new GamepadOutputCommand(
                Kind: GamepadOutputKind.Raw,
                Led: default,
                Raw: data.ToArray(),
                Rumble: default,
                TriggerRumble: default
            ),
            required: GamepadOutputCapabilities.RawEffect
        );
    }
    /// <inheritdoc />
    public bool SetHomeLedPattern(in HomeLedPattern pattern) {
        return TryEnqueue(
            command: new GamepadOutputCommand(
                HomeLedPattern: pattern,
                Kind: GamepadOutputKind.HomeLedPattern,
                Led: default,
                Raw: null,
                Rumble: default,
                TriggerRumble: default
            ),
            required: GamepadOutputCapabilities.HomeLedPattern
        );
    }
    /// <inheritdoc />
    public bool SetLed(in LedColor color) {
        return TryEnqueue(
            command: new GamepadOutputCommand(
                Kind: GamepadOutputKind.Led,
                Led: color,
                Raw: null,
                Rumble: default,
                TriggerRumble: default
            ),
            required: GamepadOutputCapabilities.Led
        );
    }
    /// <inheritdoc />
    public bool SetTriggerEffect(in TriggerEffectSpec left, in TriggerEffectSpec right) {
        return TryEnqueue(
            command: new GamepadOutputCommand(
                Kind: GamepadOutputKind.TriggerEffect,
                Led: default,
                Raw: null,
                Rumble: default,
                TriggerRumble: default,
                TriggerEffectLeft: left,
                TriggerEffectRight: right
            ),
            required: GamepadOutputCapabilities.TriggerEffect
        );
    }
    /// <inheritdoc />
    public bool SetTriggerEffectAt(in TriggerEffectSpec left, in TriggerEffectSpec right, ulong fireAtTick) {
        return TryEnqueue(
            command: new GamepadOutputCommand(
                Kind: GamepadOutputKind.TriggerEffect,
                Led: default,
                Raw: null,
                Rumble: default,
                ScheduleTick: fireAtTick,
                TriggerEffectLeft: left,
                TriggerEffectRight: right,
                TriggerRumble: default
            ),
            required: GamepadOutputCapabilities.TriggerEffect
        );
    }
}
