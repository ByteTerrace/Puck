using System.Numerics;
using Puck.Abstractions;
using Puck.Commands;
using Puck.Input;
using Puck.Input.Devices;
using Puck.Input.Output;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>
/// A controller read through its kernel driver, or Steam's virtual pad, feeding the same coalescer and output queue as
/// every other pad. It sleeps until the controller reports something or the game sends it something. On a Steam Deck under
/// Steam, a <see cref="SteamDeckMotionLink"/> adds the motion sensors and the trackpad haptics the virtual pad lacks.
/// </summary>
/// <remarks>Rumble goes out on a loop of its own: a virtual pad's driver is another process, and a write waits for it to
/// answer. Only the newest rumble is written, so a slow answer drops the ones it overtook.</remarks>
internal sealed class EvdevGamepadConnection : IGamepadConnection {
    private const int EventBatch = 64;
    private const ushort MaximumRumbleMilliseconds = 0x7FFF;    // the kernel refuses a longer effect

    private readonly CancellationTokenSource m_cancellation = new();
    private readonly IInputClock m_clock;
    private readonly IEvdevDevice m_device;
    private readonly Action<string>? m_diagnostics;
    private readonly Lock m_gate = new();
    private readonly EvdevGamepadMap m_map;
    private readonly GamepadOutput m_output;
    private readonly GamepadOutputQueue m_outputQueue;
    private readonly SemaphoreSlim m_outputReady = new(initialCount: 0);
    private readonly TimeProvider m_time;

    private bool m_disposed;
    private volatile bool m_faulted;
    private bool m_hasControls;
    private GamepadState m_latest = GamepadState.Neutral;
    private volatile SteamDeckMotionLink? m_motion;
    private bool m_outputStarted;
    private bool m_rumbleFailed;
    private ulong m_sequence;

    /// <summary>Creates a connection over an opened node. It reads nothing until <see cref="Start"/>.</summary>
    /// <param name="pad">The controller.</param>
    /// <param name="device">The opened node; the connection owns it.</param>
    /// <param name="motion">The Steam Deck's motion link, or <see langword="null"/>; the connection owns it.</param>
    /// <param name="playerIndex">The zero-based player slot.</param>
    /// <param name="clock">The capture clock that stamps each report's arrival.</param>
    /// <param name="time">The clock rumble expires on.</param>
    /// <param name="diagnostics">The optional lifecycle diagnostic sink.</param>
    public EvdevGamepadConnection(EventGamepad pad, IEvdevDevice device, SteamDeckMotionLink? motion, int playerIndex, IInputClock clock, TimeProvider time, Action<string>? diagnostics) {
        Pad = pad;
        PlayerIndex = playerIndex;
        m_clock = clock;
        m_device = device;
        m_diagnostics = diagnostics;
        m_map = new EvdevGamepadMap(
            axis: device.ReadAxis,
            node: pad.Node,
            sendsFaceButtonsByLabel: pad.SendsFaceButtonsByLabel
        );
        m_motion = motion;
        m_outputQueue = new GamepadOutputQueue(enqueued: () => _ = m_outputReady.Release());
        m_time = time;
        DeviceId = InputDeviceId.FromKey(key: pad.IdentityKey);

        var haptics = (motion?.SupportedTrackpadHaptics ?? TrackpadHapticKinds.None);

        m_output = new GamepadOutput(
            capabilities: (
                (device.CanRumble ? GamepadOutputCapabilities.Rumble : GamepadOutputCapabilities.None) |
                ((haptics == TrackpadHapticKinds.None) ? GamepadOutputCapabilities.None : GamepadOutputCapabilities.TrackpadHaptics)
            ),
            deviceId: DeviceId,
            queue: m_outputQueue,
            trackpadHaptics: haptics
        );
    }

    /// <summary>The controller this connection reads.</summary>
    public EventGamepad Pad { get; }
    /// <summary>The node the motion link reads, or <see langword="null"/> when there is no live link.</summary>
    public string? MotionPath => m_motion?.DevicePath;
    /// <inheritdoc />
    public GamepadCoalescer Coalescer { get; } = new();
    /// <inheritdoc />
    public InputDeviceId DeviceId { get; }
    /// <inheritdoc />
    public GamepadInputCapabilities InputCapabilities => (
        (m_map.HasAnalogTriggers ? GamepadInputCapabilities.AnalogTriggers : GamepadInputCapabilities.None) |
        ((m_motion is null) ? GamepadInputCapabilities.None : GamepadInputCapabilities.Gyro) |
        // A drain can still hold the link's last sample when the link goes away.
        ((Pad.Family == GamepadType.SteamDeck) ? GamepadInputCapabilities.MotionRequiresOptIn : GamepadInputCapabilities.None)
    );
    /// <inheritdoc />
    public bool IsFaulted => m_faulted;
    /// <inheritdoc />
    public string Key => Pad.Node.Path;
    /// <inheritdoc />
    public string Name => Pad.Name;
    /// <inheritdoc />
    public IGamepadOutput Output => m_output;
    /// <inheritdoc />
    public int PlayerIndex { get; }
    /// <inheritdoc />
    public GamepadType Type => Pad.Family;

    /// <summary>Records the controller's battery, which the kernel reports apart from its controls.</summary>
    /// <param name="power">The battery.</param>
    public void ApplyPower(GamepadPower power) {
        lock (m_gate) {
            if (m_latest.Power != power) {
                m_latest = m_latest with { IsMotionSample = false, Power = power };
                Publish();
            }
        }
    }
    /// <inheritdoc />
    public void Dispose() {
        SteamDeckMotionLink? motion;

        lock (m_gate) {
            if (m_disposed) {
                return;
            }

            m_disposed = true;
            motion = m_motion;
            m_motion = null;
        }

        m_faulted = true;
        m_output.Kill();
        // The loops end on the token or on the closed node, whichever they see first, and own nothing that outlives them.
        m_cancellation.Cancel();
        motion?.Dispose();
        m_device.Dispose();
    }
    /// <summary>Takes a motion link in place of one that ended, after the Deck's controller came back from a suspend.</summary>
    /// <param name="motion">The link; the connection owns it.</param>
    [OffPool(reason: OffPoolReason.Io)]
    public void ReplaceMotion(SteamDeckMotionLink motion) {
        bool startOutput;

        lock (m_gate) {
            if (m_disposed) {
                motion.Dispose();

                return;
            }

            m_motion = motion;
            m_output.SetTrackpadHaptics(trackpadHaptics: motion.SupportedTrackpadHaptics);
            startOutput = (!m_outputStarted && (m_output.Capabilities != GamepadOutputCapabilities.None));
            m_outputStarted |= startOutput;
        }

        if (startOutput) {
            _ = Task.Run(function: () => RunOutputAsync(cancellationToken: m_cancellation.Token));
        }

        _ = Task.Run(function: () => RunMotionAsync(cancellationToken: m_cancellation.Token, motion: motion));
    }
    /// <inheritdoc />
    [OffPool(reason: OffPoolReason.Io)]
    public void Start() {
        var cancellationToken = m_cancellation.Token;
        bool startOutput;

        lock (m_gate) {
            if (m_disposed) {
                return;
            }

            startOutput = (!m_outputStarted && (m_output.Capabilities != GamepadOutputCapabilities.None));
            m_outputStarted |= startOutput;
        }

        _ = Task.Run(function: () => RunInputAsync(cancellationToken: cancellationToken));

        if (startOutput) {
            _ = Task.Run(function: () => RunOutputAsync(cancellationToken: cancellationToken));
        }

        if (m_motion is { } motion) {
            _ = Task.Run(function: () => RunMotionAsync(cancellationToken: cancellationToken, motion: motion));
        }
    }

    private void Fault(Exception exception) {
        m_faulted = true;
        m_output.Kill();
        m_diagnostics?.Invoke(obj: $"[gamepad] {Name} is gone: {exception.Message}");
    }
    // Publishes the latest state under the gate, stamped as it arrives. The first state published is the pad's baseline, so
    // a battery or a motion sample that comes before the controls waits for them: without them a button already held would
    // read as a press.
    private void Publish(bool discardPendingGyro = false) {
        if (!m_hasControls) {
            return;
        }

        m_latest = m_latest with {
            ArrivalTicks = m_clock.NowTicks,
            SequenceNumber = ++m_sequence,
        };
        Coalescer.Update(discardPendingGyro: discardPendingGyro, state: in m_latest);
    }
    private void ClearMotion() {
        m_latest = m_latest with {
            Accelerometer = Vector3.Zero,
            Gyro = Vector3.Zero,
            IsMotionSample = false,
            Orientation = Quaternion.Identity,
        };
        Publish(discardPendingGyro: true);
    }
    private void PublishControls() {
        var controls = m_map.Read();

        lock (m_gate) {
            m_latest = m_latest with {
                Buttons = controls.Buttons,
                IsMotionSample = false,
                LeftStick = controls.LeftStick,
                LeftTrigger = controls.LeftTrigger,
                RightStick = controls.RightStick,
                RightTrigger = controls.RightTrigger,
            };
            m_hasControls = true;
            Publish();
            m_motion?.ObservePad(state: in m_latest);
        }
    }
    private async Task RunInputAsync(CancellationToken cancellationToken) {
        var events = new EvdevEvent[EventBatch];

        try {
            // What is held when the pad arrives is its baseline, not a press.
            m_map.Load(axis: m_device.ReadAxis, keys: m_device.ReadKeys());
            PublishControls();

            while (true) {
                var read = await m_device.ReadAsync(
                    buffer: events,
                    cancellationToken: cancellationToken
                );

                for (var index = 0; (index < read); ++index) {
                    switch (m_map.Apply(input: in events[index])) {
                        case EvdevOutcome.Report:
                            PublishControls();

                            break;
                        case EvdevOutcome.Reload:
                            m_map.Load(axis: m_device.ReadAxis, keys: m_device.ReadKeys());
                            PublishControls();

                            break;
                    }
                }
            }
        } catch (Exception) when (cancellationToken.IsCancellationRequested) {
            // Let go of; the closed node can end a read before the token does.
        } catch (Exception exception) {
            // Unplugged, or Steam closed its virtual pad. The manager drops the pad at its next drain, which releases
            // everything it held.
            Fault(exception: exception);
        }
    }
    private async Task RunMotionAsync(SteamDeckMotionLink motion, CancellationToken cancellationToken) {
        try {
            while (true) {
                var next = await motion.ReadAsync(cancellationToken: cancellationToken);

                lock (m_gate) {
                    if (next is not { } sample) {
                        ClearMotion();

                        continue;
                    }

                    m_latest = m_latest with {
                        Accelerometer = sample.Accelerometer,
                        Gyro = sample.Gyro,
                        IsMotionSample = true,
                        Orientation = sample.Orientation,
                        SensorTimestamp = sample.PacketNumber,
                    };
                    Publish();
                }
            }
        } catch (Exception) when (cancellationToken.IsCancellationRequested) {
            // Let go of with the pad.
        } catch (Exception exception) {
            // Suspended, or taken back. The pad itself plays on; the source opens a new link when the node is back.
            m_diagnostics?.Invoke(obj: $"[gamepad] {Name} lost its motion sensors: {exception.Message}");

            lock (m_gate) {
                if (ReferenceEquals(objA: m_motion, objB: motion)) {
                    m_motion = null;
                    m_output.SetTrackpadHaptics(trackpadHaptics: TrackpadHapticKinds.None);
                    ClearMotion();
                }
            }

            motion.Dispose();
        }
    }
    private async Task RunOutputAsync(CancellationToken cancellationToken) {
        var expires = long.MaxValue;

        try {
            while (true) {
                var isDue = !await WaitForOutputAsync(
                    cancellationToken: cancellationToken,
                    expires: expires
                );
                RumbleEffect? newest = null;

                while (m_outputQueue.TryDequeue(command: out var command)) {
                    switch (command.Kind) {
                        case GamepadOutputKind.Rumble:
                            newest = command.Rumble;

                            break;
                        case GamepadOutputKind.HdRumble:
                            newest = new RumbleEffect(
                                DurationMilliseconds: command.HdRumble.DurationMilliseconds,
                                HighFrequency: MathF.Max(x: command.HdRumble.Left.High.Amplitude, y: command.HdRumble.Right.High.Amplitude),
                                LowFrequency: MathF.Max(x: command.HdRumble.Left.Low.Amplitude, y: command.HdRumble.Right.Low.Amplitude)
                            );

                            break;
                        case GamepadOutputKind.TrackpadHaptic:
                            m_motion?.PlayTrackpadHaptic(effect: command.TrackpadHaptic);

                            break;
                    }
                }

                if (newest is { } effect) {
                    expires = Play(effect: effect);
                } else if (isDue) {
                    // Steam's pad is told to stop too: its driver is not known to end an effect by its length.
                    expires = Play(effect: RumbleEffect.Off);
                }
            }
        } catch (Exception) when (cancellationToken.IsCancellationRequested) {
            // Let go of; closing the node stops its motors.
        } catch (ObjectDisposedException) {
            // As above.
        }
    }
    private long Play(RumbleEffect effect) {
        var low = ((effect.DurationMilliseconds == 0u) ? 0f : GamepadNormalization.NormalizeIntensity(intensity: effect.LowFrequency));
        var high = ((effect.DurationMilliseconds == 0u) ? 0f : GamepadNormalization.NormalizeIntensity(intensity: effect.HighFrequency));
        var milliseconds = ((ushort)Math.Min(val1: effect.DurationMilliseconds, val2: MaximumRumbleMilliseconds));

        var played = m_device.TryRumble(
            milliseconds: milliseconds,
            strong: ((ushort)(low * ushort.MaxValue)),
            weak: ((ushort)(high * ushort.MaxValue))
        );

        if (!played && !m_rumbleFailed) {
            m_diagnostics?.Invoke(obj: $"[gamepad] {Name} on {Key} refused rumble during force-feedback upload or playback");
        }

        m_rumbleFailed = !played;

        return (((low > 0f) || (high > 0f))
            ? m_time.TimestampAfter(milliseconds: milliseconds)
            : long.MaxValue
        );
    }
    // True when a command is queued, false when the running rumble's time ran out first.
    private async Task<bool> WaitForOutputAsync(long expires, CancellationToken cancellationToken) {
        if (expires == long.MaxValue) {
            await m_outputReady.WaitAsync(cancellationToken: cancellationToken);

            return true;
        }

        var left = (expires - m_time.GetTimestamp());

        if (left <= 0L) {
            return false;
        }

        using var due = new CancellationTokenSource(
            delay: TimeSpan.FromSeconds(value: (left / ((double)m_time.TimestampFrequency))),
            timeProvider: m_time
        );
        using var settled = CancellationTokenSource.CreateLinkedTokenSource(
            token1: cancellationToken,
            token2: due.Token
        );

        try {
            await m_outputReady.WaitAsync(cancellationToken: settled.Token);

            return true;
        } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
            return false;
        }
    }
}
