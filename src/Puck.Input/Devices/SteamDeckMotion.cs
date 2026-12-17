using System.Numerics;

namespace Puck.Input.Devices;

/// <summary>One fused motion sample of a Steam Deck.</summary>
/// <param name="Gyro">The angular velocity, in radians per second, in the fusion frame.</param>
/// <param name="Accelerometer">The specific force, in g, in the fusion frame.</param>
/// <param name="Orientation">The fused pose.</param>
/// <param name="PacketNumber">The report counter the sample came from.</param>
public readonly record struct SteamDeckMotionSample(Vector3 Gyro, Vector3 Accelerometer, Quaternion Orientation, uint PacketNumber);

/// <summary>
/// The motion half of a Steam Deck's report stream, shared by the native parser and the link that runs beside Steam:
/// it fuses each new sample and turns the sensors back on when something turned them off.
/// </summary>
/// <remarks>The sensors are off when all six axes read zero. The setting is sent at the first such report and then at
/// most every <see cref="EnableRetrySeconds"/> while they stay off, the cadence SteamDeckGyroDSU and chiaki-ng use.</remarks>
internal sealed class SteamDeckMotion(SteamFeatureChannel feature, Action<string>? diagnostics) {
    /// <summary>The shortest spacing of two requests to turn the sensors on.</summary>
    public const int EnableRetrySeconds = 4;

    private const uint RetryPackets = ((uint)(EnableRetrySeconds / SteamDeckReport.IntervalSeconds));

    private readonly ImuOrientationTracker m_tracker = new();

    private bool m_hasPacket;
    private int m_observed;
    private uint m_lastPacket;
    private SteamDeckMotionSample m_latest = new(Accelerometer: Vector3.Zero, Gyro: Vector3.Zero, Orientation: Quaternion.Identity, PacketNumber: 0u);
    private uint m_retryIn;

    /// <summary>The last sample.</summary>
    public SteamDeckMotionSample Latest => m_latest;

    // Bound the hardware evidence per connection. Keep the first off and live readings, then the first
    // substantial turn in each direction on each axis. No button, touch, identity or continuous event log.
    private void Observe(ReadOnlySpan<byte> state, uint packet, Vector3 gyro, Vector3 acceleration) {
        if ((diagnostics is null) || (m_observed == 0xFF)) {
            return;
        }

        static int Direction(float rate) => ((rate > 0.5f) ? 1 : ((rate < -0.5f) ? 2 : 0));

        var signs = (Direction(rate: gyro.X) | (Direction(rate: gyro.Y) << 2) | (Direction(rate: gyro.Z) << 4));
        var flags = (signs | (SteamDeckReport.IsMotionOff(state: state) ? 64 : 128));

        if ((flags & ~m_observed) != 0) {
            m_observed |= flags;
            diagnostics(obj: FormattableString.Invariant($"[gamepad] SteamDeck IMU packet={packet} accel+gyroLE={Convert.ToHexString(bytes: SteamDeckReport.Sensors(state: state))} g={acceleration:F3} rad/s={gyro:F3}"));
        }
    }

    /// <summary>Takes one state report.</summary>
    /// <param name="state">The report, from its version field on.</param>
    /// <param name="mayEnable">Whether the motion sensors may be asked to turn on when they read zero; <see langword="false"/>
    /// while a Steam menu is open.</param>
    /// <returns>Whether the report carried a new sample, now in <see cref="Latest"/>.</returns>
    public bool Take(ReadOnlySpan<byte> state, bool mayEnable = true) {
        var packet = SteamDeckReport.PacketNumber(state: state);
        var elapsed = (m_hasPacket ? unchecked(packet - m_lastPacket) : 1u);

        if (elapsed == 0u) {
            return false;
        }

        m_hasPacket = true;
        m_lastPacket = packet;
        m_retryIn = ((elapsed >= m_retryIn) ? 0u : (m_retryIn - elapsed));

        if (SteamDeckReport.IsMotionOff(state: state)) {
            Observe(acceleration: default, gyro: default, packet: packet, state: state);
            if (mayEnable && (m_retryIn == 0u)) {
                m_retryIn = RetryPackets;
                _ = feature.Send(
                    command: SteamSharedWrites.CommandSetSettings,
                    payload: SteamSharedWrites.EnableMotionPayload
                );
            }

            // No sample: the consumer sees a controller without motion until the sensors answer.
            m_latest = m_latest with { Accelerometer = Vector3.Zero, Gyro = Vector3.Zero, PacketNumber = packet };

            return false;
        }

        var accelerometer = SteamDeckReport.ReadAccelerometer(state: state);
        var gyro = SteamDeckReport.ReadGyro(state: state);
        Observe(acceleration: accelerometer, gyro: gyro, packet: packet, state: state);

        m_latest = new SteamDeckMotionSample(
            Accelerometer: accelerometer,
            Gyro: gyro,
            Orientation: m_tracker.Update(
                accelerometerG: accelerometer,
                deltaSeconds: m_tracker.ElapsedSeconds(
                    mask: uint.MaxValue,
                    secondsPerUnit: SteamDeckReport.IntervalSeconds,
                    timestamp: packet
                ),
                gyroRadiansPerSecond: gyro
            ),
            PacketNumber: packet
        );

        return true;
    }
}
