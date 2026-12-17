// The state report layout and button bits follow SDL's SDL_hidapi_steamdeck.c and controller_structs.h, which is used
// under the zlib license:
//
//   Simple DirectMedia Layer
//   Copyright (C) 2023 Max Maisel <max.maisel@posteo.de>
//   Copyright (C) 1997-2026 Sam Lantinga <slouken@libsdl.org>
//
//   This software is provided 'as-is', without any express or implied warranty. In no event will the authors be held
//   liable for any damages arising from the use of this software. Permission is granted to anyone to use this software
//   for any purpose, including commercial applications, and to alter it and redistribute it freely, subject to the
//   following restrictions: 1. The origin of this software must not be misrepresented; you must not claim that you wrote
//   the original software. If you use this software in a product, an acknowledgment in the product documentation would be
//   appreciated but is not required. 2. Altered source versions must be plainly marked as such, and must not be
//   misrepresented as being the original software. 3. This notice may not be removed or altered from any source
//   distribution.
//
// This is an altered version.

using System.Buffers.Binary;
using System.Numerics;

namespace Puck.Input.Devices;

/// <summary>
/// The Steam Deck built-in controller's state report, laid out as SDL's <c>SteamDeckStatePacket_t</c> and the Linux
/// <c>hid-steam</c> driver read it: a four-byte header (version <c>0x0001</c>, type 9, length), a packet counter, 64
/// button bits, both trackpads, the motion sensors, a firmware quaternion, both triggers, both sticks and both trackpad
/// pressures. The device sends one about every 4 ms whether or not anything changed.
/// </summary>
internal static class SteamDeckReport {
    /// <summary>The spacing of two reports, in seconds (SDL, Linux).</summary>
    public const float IntervalSeconds = 0.004f;

    private const int AccelerometerOffset = 24;
    private const int ButtonsOffset = 8;
    private const int GyroOffset = 30;
    private const int LeftPadOffset = 16;
    private const int LeftPressureOffset = 56;
    private const int LeftStickOffset = 48;
    private const int LeftTriggerOffset = 44;
    private const int MinimumBytes = 60;
    private const int MotionBytes = 12;
    /// <summary>Only the six signed sensor words, in wire order, for checking the axis conversion on hardware.</summary>
    public static ReadOnlySpan<byte> Sensors(ReadOnlySpan<byte> state) => state.Slice(start: AccelerometerOffset, length: MotionBytes);
    private const int PacketNumberOffset = 4;
    private const int RightPadOffset = 20;
    private const int RightPressureOffset = 58;
    private const int RightStickOffset = 52;
    private const int RightTriggerOffset = 46;
    private const byte StateReportType = 0x09;

    // The 64 button bits, low word first (SDL STEAMDECK_LBUTTON_*, and STEAMDECK_HBUTTON_* shifted by 32).
    private const ulong ButtonLeftPadTouch = 0x0008_0000UL;
    private const ulong ButtonQuickAccess = (0x0004_0000UL << 32);
    private const ulong ButtonRightPadTouch = 0x0010_0000UL;
    private const ulong ButtonSteam = 0x0000_2000UL;

    private static ReadOnlySpan<(ulong Mask, GamepadButtons Button)> Buttons => ButtonTable;

    private static readonly (ulong Mask, GamepadButtons Button)[] ButtonTable = [
        (0x0000_0001UL, GamepadButtons.RightTriggerClick),
        (0x0000_0002UL, GamepadButtons.LeftTriggerClick),
        (0x0000_0004UL, GamepadButtons.RightShoulder),
        (0x0000_0008UL, GamepadButtons.LeftShoulder),
        (0x0000_0010UL, GamepadButtons.ButtonNorth),
        (0x0000_0020UL, GamepadButtons.ButtonEast),
        (0x0000_0040UL, GamepadButtons.ButtonWest),
        (0x0000_0080UL, GamepadButtons.ButtonSouth),
        (0x0000_0100UL, GamepadButtons.DpadUp),
        (0x0000_0200UL, GamepadButtons.DpadRight),
        (0x0000_0400UL, GamepadButtons.DpadLeft),
        (0x0000_0800UL, GamepadButtons.DpadDown),
        (0x0000_1000UL, GamepadButtons.Back),               // View
        (ButtonSteam, GamepadButtons.Guide),
        (0x0000_4000UL, GamepadButtons.Start),              // Menu
        (0x0000_8000UL, GamepadButtons.LeftGrip),           // L5
        (0x0001_0000UL, GamepadButtons.RightGrip),          // R5
        (0x0002_0000UL, GamepadButtons.TouchpadLeft),
        (0x0004_0000UL, GamepadButtons.Touchpad),
        (0x0040_0000UL, GamepadButtons.LeftStickPress),
        (0x0400_0000UL, GamepadButtons.RightStickPress),
        ((0x0000_0200UL << 32), GamepadButtons.LeftUpperGrip),    // L4
        ((0x0000_0400UL << 32), GamepadButtons.RightUpperGrip),   // R4
        ((0x0000_4000UL << 32), GamepadButtons.LeftStickTouch),
        ((0x0000_8000UL << 32), GamepadButtons.RightStickTouch),
        (ButtonQuickAccess, GamepadButtons.QuickAccess),
    ];

    /// <summary>Finds a state report in the bytes a transport delivered, with or without a leading report id.</summary>
    /// <param name="report">The delivered bytes.</param>
    /// <param name="state">The report from its version field on, when this returns <see langword="true"/>.</param>
    /// <returns>Whether the bytes are a whole state report.</returns>
    public static bool TryFind(ReadOnlySpan<byte> report, out ReadOnlySpan<byte> state) {
        state = report;

        if (
            (report.Length > MinimumBytes) &&
            (report[0] == 0)
        ) {
            state = report[1..];
        }

        return (
            (state.Length >= MinimumBytes) &&
            (state[0] == 0x01) &&
            (state[1] == 0x00) &&
            (state[2] == StateReportType)
        );
    }
    /// <summary>The report counter, which repeats when nothing new was sampled.</summary>
    public static uint PacketNumber(ReadOnlySpan<byte> state) => BinaryPrimitives.ReadUInt32LittleEndian(source: state[PacketNumberOffset..]);
    /// <summary>Whether the motion sensors are off: all six axes read exactly zero, which a live accelerometer, always
    /// under gravity, never does.</summary>
    public static bool IsMotionOff(ReadOnlySpan<byte> state) => !Sensors(state: state).ContainsAnyExcept(value: ((byte)0));
    /// <summary>Whether the Steam or quick-access button is down, either of which opens a Steam menu.</summary>
    public static bool HoldsMenuButton(ReadOnlySpan<byte> state) => ((ReadButtons(state: state) & (ButtonSteam | ButtonQuickAccess)) != 0UL);
    /// <summary>The accelerometer, in g, in the fusion frame.</summary>
    public static Vector3 ReadAccelerometer(ReadOnlySpan<byte> state) => SteamControllerInput.ReadAccelerometer(offset: AccelerometerOffset, report: state);
    /// <summary>The gyro, in radians per second, in the fusion frame.</summary>
    public static Vector3 ReadGyro(ReadOnlySpan<byte> state) => SteamControllerInput.ReadGyro(offset: GyroOffset, report: state);
    /// <summary>Every control but the motion sensors.</summary>
    public static GamepadState ReadControls(ReadOnlySpan<byte> state) {
        var raw = ReadButtons(state: state);
        var buttons = GamepadButtons.None;

        foreach (var (mask, button) in Buttons) {
            if ((raw & mask) != 0UL) {
                buttons |= button;
            }
        }

        return GamepadState.Neutral with {
            Buttons = buttons,
            IsMotionSample = false,
            LeftStick = SteamControllerInput.ReadStick(offset: LeftStickOffset, report: state),
            LeftTrigger = SteamControllerInput.ReadTrigger(offset: LeftTriggerOffset, report: state),
            RightStick = SteamControllerInput.ReadStick(offset: RightStickOffset, report: state),
            RightTrigger = SteamControllerInput.ReadTrigger(offset: RightTriggerOffset, report: state),
            // Right pad on Touch0 and left on Touch1, as on the other Steam controllers.
            Touch0 = (((raw & ButtonRightPadTouch) != 0UL)
                ? SteamControllerInput.ReadTouch(id: 0, offset: RightPadOffset, pressureOffset: RightPressureOffset, report: state)
                : default
            ),
            Touch1 = (((raw & ButtonLeftPadTouch) != 0UL)
                ? SteamControllerInput.ReadTouch(id: 1, offset: LeftPadOffset, pressureOffset: LeftPressureOffset, report: state)
                : default
            ),
        };
    }

    private static ulong ReadButtons(ReadOnlySpan<byte> state) => BinaryPrimitives.ReadUInt64LittleEndian(source: state[ButtonsOffset..]);
}
