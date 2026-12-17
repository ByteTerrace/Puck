using System.Buffers.Binary;

namespace Puck.Testing;

/// <summary>Steam Deck controller reports, laid out from SDL's <c>SteamDeckStatePacket_t</c> and the table in the Linux
/// <c>hid-steam</c> driver, not from a recording.</summary>
internal static class DeckReports {
    /// <summary>One state report as a transport delivers it: report id 0, then the 64 bytes.</summary>
    /// <param name="packet">The report counter.</param>
    /// <param name="buttons">The 64 button bits.</param>
    /// <param name="accelerometer">The raw accelerometer; by default a Deck lying flat, with gravity on Z.</param>
    /// <param name="gyro">The raw gyro.</param>
    /// <param name="leftStick">The raw left stick.</param>
    /// <param name="rightStick">The raw right stick.</param>
    /// <param name="triggers">The raw triggers.</param>
    /// <param name="leftPad">The raw left trackpad position.</param>
    /// <param name="rightPad">The raw right trackpad position.</param>
    /// <param name="pressures">The raw trackpad pressures.</param>
    public static byte[] State(
        uint packet,
        ulong buttons = 0UL,
        (int X, int Y, int Z)? accelerometer = null,
        (int X, int Y, int Z) gyro = default,
        (int X, int Y) leftStick = default,
        (int X, int Y) rightStick = default,
        (int Left, int Right) triggers = default,
        (int X, int Y) leftPad = default,
        (int X, int Y) rightPad = default,
        (int Left, int Right) pressures = default
    ) {
        var report = new byte[65];
        var state = report.AsSpan(start: 1);
        var gravity = (accelerometer ?? (0, 0, 16384));

        state[0] = 0x01;
        state[2] = 0x09;
        state[3] = 0x40;
        BinaryPrimitives.WriteUInt32LittleEndian(destination: state[4..], value: packet);
        BinaryPrimitives.WriteUInt64LittleEndian(destination: state[8..], value: buttons);

        foreach (var (offset, value) in ((int Offset, int Value)[])[
            (16, leftPad.X), (18, leftPad.Y), (20, rightPad.X), (22, rightPad.Y),
            (24, gravity.X), (26, gravity.Y), (28, gravity.Z), (30, gyro.X), (32, gyro.Y), (34, gyro.Z),
            (44, triggers.Left), (46, triggers.Right), (48, leftStick.X), (50, leftStick.Y), (52, rightStick.X), (54, rightStick.Y),
            (56, pressures.Left), (58, pressures.Right),
        ]) {
            BinaryPrimitives.WriteInt16LittleEndian(destination: state[offset..], value: unchecked((short)value));
        }

        return report;
    }
}
