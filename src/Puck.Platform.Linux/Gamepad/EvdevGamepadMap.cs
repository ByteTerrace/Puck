using System.Numerics;
using Puck.Input;
using Puck.Input.Devices;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>
/// Turns one evdev gamepad's events into the engine's normalized state. Which code carries which control follows the
/// kernel's gamepad specification (<c>Documentation/input/gamepad.rst</c>) with the places its drivers leave it: most
/// drivers name the left and top face buttons by an Xbox pad's letters (<c>BTN_X</c>, <c>BTN_Y</c>), a Bluetooth Xbox pad
/// reports its right stick and triggers as a HID device does, and some drivers split a D-pad, trigger or back button over
/// other codes.
/// </summary>
internal sealed class EvdevGamepadMap {
    private readonly Axis m_leftShoulder;
    private readonly Axis m_rightShoulder;
    private readonly Axis m_leftTrigger;
    private readonly Axis m_leftX;
    private readonly Axis m_leftY;
    private readonly Axis m_hatX;
    private readonly Axis m_hatY;
    private readonly Axis m_rightTrigger;
    private readonly Axis m_rightX;
    private readonly Axis m_rightY;
    private readonly Axis[] m_axes;
    private readonly GamepadButtons[] m_buttonByCode = new GamepadButtons[EvdevCodes.KeyCount];
    private readonly bool m_hasLeftTriggerKey;
    private readonly bool m_hasRightTriggerKey;

    private GamepadButtons m_buttons;
    private bool m_isDropping;
    private bool m_leftTriggerKey;
    private bool m_rightTriggerKey;

    /// <summary>Builds the map of one node.</summary>
    /// <param name="node">The node.</param>
    /// <param name="axis">Reads an axis' range.</param>
    /// <param name="sendsFaceButtonsByLabel">Whether the face buttons arrive by a Nintendo label rather than place.</param>
    public EvdevGamepadMap(LinuxEventNode node, Func<ushort, EvdevAxis> axis, bool sendsFaceButtonsByLabel) {
        // A Bluetooth Xbox pad in the kernel's generic HID driver: the right stick on Z and RZ, the triggers on the two
        // pedals. A pad with RX and RY has its triggers on Z and RZ, or as hid-steam does on the second hat.
        var hasRightAxes = (node.Axes.Contains(code: EvdevCodes.AxisRightX) && node.Axes.Contains(code: EvdevCodes.AxisRightY));

        m_leftX = Find(code: EvdevCodes.AxisX);
        m_leftY = Find(code: EvdevCodes.AxisY);
        m_rightX = Find(code: (hasRightAxes ? EvdevCodes.AxisRightX : EvdevCodes.AxisZ));
        m_rightY = Find(code: (hasRightAxes ? EvdevCodes.AxisRightY : EvdevCodes.AxisRightZ));
        m_leftTrigger = Trigger(hat: EvdevCodes.AxisHat2Y, pedal: EvdevCodes.AxisBrake, legacy: EvdevCodes.AxisZ);
        m_rightTrigger = Trigger(hat: EvdevCodes.AxisHat2X, pedal: EvdevCodes.AxisGas, legacy: EvdevCodes.AxisRightZ);
        m_leftShoulder = Shoulder(hat: EvdevCodes.AxisHat1Y, key: EvdevCodes.ButtonLeftShoulder);
        m_rightShoulder = Shoulder(hat: EvdevCodes.AxisHat1X, key: EvdevCodes.ButtonRightShoulder);
        m_hatX = Find(code: EvdevCodes.AxisHat0X);
        m_hatY = Find(code: EvdevCodes.AxisHat0Y);
        m_axes = [m_leftX, m_leftY, m_rightX, m_rightY, m_leftTrigger, m_rightTrigger, m_leftShoulder, m_rightShoulder, m_hatX, m_hatY];

        // hid-steam puts the left trackpad's position on the first hat; a D-pad only has three places on each axis.
        if (m_hatX.IsPresent && (m_hatX.Maximum > 1)) {
            m_hatX.IsPresent = false;
            m_hatY.IsPresent = false;
        }

        var isValve = (node.VendorId == GamepadFamilyCatalog.VendorValve);

        m_hasLeftTriggerKey = (!m_leftTrigger.IsPresent && node.Keys.Contains(code: EvdevCodes.ButtonLeftTrigger));
        m_hasRightTriggerKey = (!m_rightTrigger.IsPresent && node.Keys.Contains(code: EvdevCodes.ButtonRightTrigger));
        MapFaceButtons(
            byLabel: sendsFaceButtonsByLabel,
            // Sony's and Nintendo's drivers follow the specification's places; the rest say X and Y (SDL, hid-nintendo).
            byPlace: (node.VendorId is GamepadFamilyCatalog.VendorSony or GamepadFamilyCatalog.VendorNintendo)
        );

        foreach (var (code, button) in (ReadOnlySpan<(ushort Code, GamepadButtons Button)>)[
            (EvdevCodes.ButtonLeftShoulder, GamepadButtons.LeftShoulder),
            (EvdevCodes.ButtonRightShoulder, GamepadButtons.RightShoulder),
            (EvdevCodes.ButtonSelect, GamepadButtons.Back),
            (EvdevCodes.KeyBack, GamepadButtons.Back),
            (EvdevCodes.ButtonStart, GamepadButtons.Start),
            (EvdevCodes.ButtonMode, GamepadButtons.Guide),
            (EvdevCodes.KeyHomepage, GamepadButtons.Guide),
            (EvdevCodes.KeyRecord, GamepadButtons.Capture),
            (EvdevCodes.ButtonLeftStick, GamepadButtons.LeftStickPress),
            (EvdevCodes.ButtonRightStick, GamepadButtons.RightStickPress),
            (EvdevCodes.ButtonDpadUp, GamepadButtons.DpadUp),
            (EvdevCodes.ButtonDpadDown, GamepadButtons.DpadDown),
            (EvdevCodes.ButtonDpadLeft, GamepadButtons.DpadLeft),
            (EvdevCodes.ButtonDpadRight, GamepadButtons.DpadRight),
            // With four back buttons the first pair is the upper one; a pad with two calls them the first pair.
            (EvdevCodes.ButtonGripLeft, (node.Keys.Contains(code: EvdevCodes.ButtonGripLeft2) ? GamepadButtons.LeftUpperGrip : GamepadButtons.LeftGrip)),
            (EvdevCodes.ButtonGripRight, (node.Keys.Contains(code: EvdevCodes.ButtonGripRight2) ? GamepadButtons.RightUpperGrip : GamepadButtons.RightGrip)),
            (EvdevCodes.ButtonGripLeft2, GamepadButtons.LeftGrip),
            (EvdevCodes.ButtonGripRight2, GamepadButtons.RightGrip),
        ]) {
            m_buttonByCode[code] = button;
        }

        if (node.VendorId == GamepadFamilyCatalog.VendorMicrosoft) {
            m_buttonByCode[EvdevCodes.ButtonHappy5] = GamepadButtons.RightUpperGrip;
            m_buttonByCode[EvdevCodes.ButtonHappy6] = GamepadButtons.RightGrip;
            m_buttonByCode[EvdevCodes.ButtonHappy7] = GamepadButtons.LeftUpperGrip;
            m_buttonByCode[EvdevCodes.ButtonHappy8] = GamepadButtons.LeftGrip;
        }

        if (isValve && !node.IsSteamVirtualPad) {
            m_buttonByCode[EvdevCodes.ButtonThumb] = GamepadButtons.TouchpadLeft;
            m_buttonByCode[EvdevCodes.ButtonThumb2] = GamepadButtons.Touchpad;
            m_buttonByCode[EvdevCodes.ButtonBase] = GamepadButtons.QuickAccess;
            m_buttonByCode[EvdevCodes.ButtonLeftTrigger] = GamepadButtons.LeftTriggerClick;
            m_buttonByCode[EvdevCodes.ButtonRightTrigger] = GamepadButtons.RightTriggerClick;
            m_buttonByCode[EvdevCodes.ButtonHappy1] = GamepadButtons.LeftUpperGrip;
            m_buttonByCode[EvdevCodes.ButtonHappy2] = GamepadButtons.RightUpperGrip;
            m_buttonByCode[EvdevCodes.ButtonHappy3] = GamepadButtons.LeftGrip;
            m_buttonByCode[EvdevCodes.ButtonHappy4] = GamepadButtons.RightGrip;
        }

        Axis Find(ushort code) => new(code: code, info: (node.Axes.Contains(code: code) ? axis(arg: code) : default), isPresent: node.Axes.Contains(code: code));
        Axis Trigger(ushort hat, ushort pedal, ushort legacy) {
            // Linux gamepad spec first, then Android, then legacy Z/RZ unless those are the right stick.
            if (node.Axes.Contains(code: hat)) {
                return Find(code: hat);
            }

            return Find(code: ((!hasRightAxes || node.Axes.Contains(code: pedal)) ? pedal : legacy));
        }
        Axis Shoulder(ushort hat, ushort key) {
            var pressure = Find(code: hat);

            // Prefer a digital switch. hid-steam puts a signed trackpad coordinate on this hat.
            if (node.Keys.Contains(code: key) || (pressure.Minimum < 0)) {
                pressure.IsPresent = false;
            }

            return pressure;
        }
    }

    /// <summary>Whether the pad has triggers with travel.</summary>
    public bool HasAnalogTriggers => (m_leftTrigger.IsPresent && m_rightTrigger.IsPresent);

    /// <summary>Takes one event.</summary>
    /// <param name="input">The event.</param>
    /// <returns>What it means for the state.</returns>
    public EvdevOutcome Apply(in EvdevEvent input) {
        if (input.Type == EvdevCodes.TypeSynchronize) {
            if (input.Code == EvdevCodes.SynchronizeDropped) {
                // The kernel's buffer overflowed. What is left of it describes a moment between two that were lost, so the
                // state is read whole once the next report ends.
                m_isDropping = true;

                return EvdevOutcome.None;
            }

            if (input.Code != EvdevCodes.SynchronizeReport) {
                return EvdevOutcome.None;
            }

            var outcome = (m_isDropping ? EvdevOutcome.Reload : EvdevOutcome.Report);

            m_isDropping = false;

            return outcome;
        }

        if (m_isDropping) {
            return EvdevOutcome.None;
        }

        if (input.Type == EvdevCodes.TypeKey) {
            SetKey(code: input.Code, isDown: (input.Value != 0));
        } else if (input.Type == EvdevCodes.TypeAbsolute) {
            foreach (var axis in m_axes) {
                if (axis.IsPresent && (axis.Code == input.Code)) {
                    axis.Value = input.Value;
                }
            }
        }

        return EvdevOutcome.None;
    }
    /// <summary>Replaces the whole state with what the device holds now.</summary>
    /// <param name="keys">The keys now down.</param>
    /// <param name="axis">Reads an axis' current value.</param>
    public void Load(EvdevCodeSet keys, Func<ushort, EvdevAxis> axis) {
        m_buttons = GamepadButtons.None;

        for (var code = 0; (code < EvdevCodes.KeyCount); ++code) {
            if (keys.Contains(code: code)) {
                SetKey(code: ((ushort)code), isDown: true);
            }
        }

        m_leftTriggerKey = keys.Contains(code: EvdevCodes.ButtonLeftTrigger);
        m_rightTriggerKey = keys.Contains(code: EvdevCodes.ButtonRightTrigger);

        foreach (var present in m_axes) {
            if (present.IsPresent) {
                present.Value = axis(arg: present.Code).Value;
            }
        }

        // The kernel holds zero for an axis that has not reported yet, which on a pad whose stick runs from zero up is a
        // corner no thumb reaches. A Bluetooth pad nobody has touched would otherwise start at full deflection.
        Center(x: m_leftX, y: m_leftY);
        Center(x: m_rightX, y: m_rightY);
    }
    /// <summary>Reads the state.</summary>
    public GamepadState Read() {
        var buttons = m_buttons;

        if (m_leftShoulder.IsPresent && (m_leftShoulder.ReadTravel() >= 0.5f)) {
            buttons |= GamepadButtons.LeftShoulder;
        }

        if (m_rightShoulder.IsPresent && (m_rightShoulder.ReadTravel() >= 0.5f)) {
            buttons |= GamepadButtons.RightShoulder;
        }

        if (m_hatX.IsPresent) {
            buttons |= ((m_hatX.Value < 0) ? GamepadButtons.DpadLeft : ((m_hatX.Value > 0) ? GamepadButtons.DpadRight : GamepadButtons.None));
        }

        if (m_hatY.IsPresent) {
            buttons |= ((m_hatY.Value < 0) ? GamepadButtons.DpadUp : ((m_hatY.Value > 0) ? GamepadButtons.DpadDown : GamepadButtons.None));
        }

        return GamepadState.Neutral with {
            Buttons = buttons,
            IsMotionSample = false,
            LeftStick = ReadStick(x: m_leftX, y: m_leftY),
            LeftTrigger = ReadTrigger(axis: m_leftTrigger, hasKey: m_hasLeftTriggerKey, key: m_leftTriggerKey),
            RightStick = ReadStick(x: m_rightX, y: m_rightY),
            RightTrigger = ReadTrigger(axis: m_rightTrigger, hasKey: m_hasRightTriggerKey, key: m_rightTriggerKey),
        };
    }

    private static void Center(Axis x, Axis y) {
        if (
            x.IsPresent &&
            y.IsPresent &&
            (x.Minimum >= 0) &&
            (x.Value == x.Minimum) &&
            (y.Value == y.Minimum)
        ) {
            x.Value = x.Centre;
            y.Value = y.Centre;
        }
    }
    private static Vector2 ReadStick(Axis x, Axis y) => ((x.IsPresent && y.IsPresent)
        ? GamepadNormalization.ApplyRadialDeadzone(
            deadzone: GamepadNormalization.DefaultStickDeadzone,
            // Evdev's Y grows downward.
            stick: new Vector2(x: x.ReadCentred(), y: -y.ReadCentred())
        )
        : Vector2.Zero
    );
    private static float ReadTrigger(Axis axis, bool hasKey, bool key) => (axis.IsPresent
        ? axis.ReadTravel()
        : ((hasKey && key) ? 1f : 0f)
    );

    private void MapFaceButtons(bool byLabel, bool byPlace) {
        var north = (byPlace ? EvdevCodes.ButtonNorth : EvdevCodes.ButtonWest);
        var west = (byPlace ? EvdevCodes.ButtonWest : EvdevCodes.ButtonNorth);

        m_buttonByCode[EvdevCodes.ButtonSouth] = (byLabel ? GamepadButtons.ButtonEast : GamepadButtons.ButtonSouth);
        m_buttonByCode[EvdevCodes.ButtonEast] = (byLabel ? GamepadButtons.ButtonSouth : GamepadButtons.ButtonEast);
        m_buttonByCode[west] = (byLabel ? GamepadButtons.ButtonNorth : GamepadButtons.ButtonWest);
        m_buttonByCode[north] = (byLabel ? GamepadButtons.ButtonWest : GamepadButtons.ButtonNorth);
    }
    private void SetKey(ushort code, bool isDown) {
        if (code == EvdevCodes.ButtonLeftTrigger) {
            m_leftTriggerKey = isDown;
        } else if (code == EvdevCodes.ButtonRightTrigger) {
            m_rightTriggerKey = isDown;
        }

        if (code < m_buttonByCode.Length) {
            m_buttons = (isDown
                ? (m_buttons | m_buttonByCode[code])
                : (m_buttons & ~m_buttonByCode[code])
            );
        }
    }

    private sealed class Axis(ushort code, EvdevAxis info, bool isPresent) {
        public ushort Code { get; } = code;
        // An axis with no range reports nothing.
        public bool IsPresent { get; set; } = (isPresent && (info.Maximum > info.Minimum));
        public int Maximum { get; } = info.Maximum;
        public int Minimum { get; } = info.Minimum;
        public int Value { get; set; } = info.Value;

        // The middle of the range, rounded up: 0 for -32768..32767 and 128 for 0..255, where a stick at rest reads.
        public int Centre => ((int)((((long)Minimum) + Maximum + 1L) / 2L));

        public float ReadCentred() {
            var offset = (Value - Centre);

            return Math.Clamp(
                max: 1f,
                min: -1f,
                value: (offset / ((float)((offset < 0) ? (Centre - Minimum) : (Maximum - Centre))))
            );
        }
        public float ReadTravel() => GamepadNormalization.NormalizeTrigger(
            range: Maximum,
            raw: Value,
            threshold: Math.Min(val1: (Minimum + info.Flat), val2: (Maximum - 1))
        );
    }
}
/// <summary>What an event means for a gamepad's state.</summary>
internal enum EvdevOutcome {
    /// <summary>Nothing yet: the report it belongs to has not ended.</summary>
    None = 0,
    /// <summary>The report ended; the state is whole.</summary>
    Report = 1,
    /// <summary>Events were lost; the state must be loaded from the device.</summary>
    Reload = 2,
}
