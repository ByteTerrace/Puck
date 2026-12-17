using System.Numerics;

namespace Puck.Input.Devices;

/// <summary>
/// Bridges a device's high-rate I/O loop to the per-frame consumer. The I/O loop calls <see cref="Update"/>
/// as reports arrive; the frame thread calls <see cref="Drain"/> once per frame. Continuous axes keep their
/// latest value, button press/release edges are accumulated so taps falling entirely between two frames are
/// never lost, and gyro samples are averaged so the reported angular velocity is frame-rate independent. All
/// access is guarded so the two threads never tear a read.
/// </summary>
public sealed class GamepadCoalescer {
    private readonly Lock m_gate = new();
    private GamepadState m_latest = GamepadState.Neutral;

    private Vector3 m_gyro;
    private int m_gyroSamples;
    private bool m_hasSample;
    private GamepadButtonEdges m_pressEdges;
    private GamepadButtons m_pressed;
    private GamepadButtons m_previousButtons;
    private GamepadButtons m_released;

    /// <summary>Gets the most recent normalized state without taking the frame's edges or motion samples
    /// (<see cref="GamepadState.Neutral"/> until a report arrives).</summary>
    public GamepadState Latest {
        get {
            lock (m_gate) {
                return m_latest;
            }
        }
    }

    /// <summary>Clears every retained sample before a receiver slot begins carrying another controller,
    /// converting any still-held button into a pending release edge.</summary>
    public void Reset() {
        lock (m_gate) {
            // A button still down when the stream ends can never report its own let-go; without the converted
            // edge, a command dispatched from its press stays held downstream. A release for a button the
            // consumer never saw pressed is inert at the binding.
            m_released |= m_previousButtons | m_pressed;
            m_gyro = Vector3.Zero;
            m_gyroSamples = 0;
            m_hasSample = false;
            m_latest = GamepadState.Neutral;
            m_pressed = GamepadButtons.None;
            m_pressEdges = default;
            m_previousButtons = GamepadButtons.None;
        }
    }
    /// <summary>Takes this frame's coalesced view and resets the transient edge/motion accumulators.</summary>
    /// <param name="latest">The most recent normalized state.</param>
    /// <param name="pressed">Buttons that transitioned to pressed since the last drain.</param>
    /// <param name="released">Buttons that transitioned to released since the last drain.</param>
    /// <param name="gyro">
    /// The mean gyro angular velocity (radians/second) over the reports seen since the last drain. Averaging
    /// (rather than summing) keeps the value a true angular velocity, independent of how many reports happened
    /// to land in the frame.
    /// </param>
    /// <param name="pressEdges">
    /// The arrival-time stamp of each button's first press since the last drain, indexed by button bit; a zero
    /// slot means that button did not press this window. Lets a consumer stamp each press edge at its true
    /// sub-frame time.
    /// </param>
    /// <returns><see langword="true"/> once at least one report has been seen; otherwise <see langword="false"/>.</returns>
    public bool Drain(
        out GamepadState latest,
        out GamepadButtons pressed,
        out GamepadButtons released,
        out Vector3 gyro,
        out GamepadButtonEdges pressEdges
    ) {
        lock (m_gate) {
            latest = m_latest;
            pressed = m_pressed;
            released = m_released;
            pressEdges = m_pressEdges;
            gyro = ((m_gyroSamples > 0)
                ? (m_gyro / m_gyroSamples)
                : Vector3.Zero
            );

            m_gyro = Vector3.Zero;
            m_gyroSamples = 0;
            m_pressed = GamepadButtons.None;
            m_pressEdges = default;
            m_released = GamepadButtons.None;

            return m_hasSample;
        }
    }
    /// <summary>Records a freshly parsed report (called on the device I/O loop).</summary>
    /// <param name="state">The normalized state decoded from the report.</param>
    /// <param name="discardPendingGyro">Whether the motion stream ended and any undrained motion must be dropped
    /// while preserving the buttons and their edges.</param>
    public void Update(in GamepadState state, bool discardPendingGyro = false) {
        lock (m_gate) {
            // Prime the button baseline on the very first report so buttons already held at connect time do not
            // register as spurious edges; only diff against a real prior state thereafter. Both press and
            // release edges are accumulated — a release is inert by default at the binding
            // (CommandBinding.ActivateOn ignores Completed), so it updates held state without re-firing a
            // press-driven handler.
            if (m_hasSample) {
                var newlyPressed = state.Buttons & ~m_previousButtons;

                // Stamp each button's FIRST press in this window with the report's arrival time, so a snapshot
                // capture gives every press its true sub-frame edge time. Bits already pressed this window keep
                // their first stamp.
                var fresh = ((uint)(newlyPressed & ~m_pressed));

                while (fresh != 0u) {
                    var index = BitOperations.TrailingZeroCount(value: fresh);

                    m_pressEdges[index] = state.ArrivalTicks;
                    fresh &= (fresh - 1u);
                }

                m_pressed |= newlyPressed;
                m_released |= ~state.Buttons & m_previousButtons;
            }

            m_previousButtons = state.Buttons;

            if (discardPendingGyro) {
                m_gyro = Vector3.Zero;
                m_gyroSamples = 0;
            }

            if (state.IsMotionSample) {
                m_gyro += state.Gyro;
                ++m_gyroSamples;
            }

            m_latest = state;
            m_hasSample = true;
        }
    }
}
