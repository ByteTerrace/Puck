namespace Puck.Platform.Linux.Gamepad;

/// <summary>The evdev event types and the key and axis codes a gamepad reports (<c>linux/input-event-codes.h</c>).</summary>
internal static class EvdevCodes {
    public const ushort TypeSynchronize = 0x00;
    public const ushort TypeKey = 0x01;
    public const ushort TypeAbsolute = 0x03;

    public const ushort SynchronizeReport = 0;
    public const ushort SynchronizeDropped = 3;

    public const ushort KeyBack = 158;
    public const ushort KeyRecord = 167;
    public const ushort KeyHomepage = 172;

    public const ushort ButtonJoystick = 0x120;
    public const ushort ButtonThumb = 0x121;       // hid-steam: the left trackpad click
    public const ushort ButtonThumb2 = 0x122;      // hid-steam: the right trackpad click
    public const ushort ButtonBase = 0x126;        // hid-steam: the quick-access button
    public const ushort ButtonDead = 0x12F;
    public const ushort ButtonSouth = 0x130;       // BTN_A, BTN_GAMEPAD
    public const ushort ButtonEast = 0x131;        // BTN_B
    public const ushort ButtonNorth = 0x133;       // BTN_X
    public const ushort ButtonWest = 0x134;        // BTN_Y
    public const ushort ButtonLeftShoulder = 0x136;
    public const ushort ButtonRightShoulder = 0x137;
    public const ushort ButtonLeftTrigger = 0x138;
    public const ushort ButtonRightTrigger = 0x139;
    public const ushort ButtonSelect = 0x13A;
    public const ushort ButtonStart = 0x13B;
    public const ushort ButtonMode = 0x13C;
    public const ushort ButtonLeftStick = 0x13D;
    public const ushort ButtonRightStick = 0x13E;
    public const ushort ButtonDpadUp = 0x220;
    public const ushort ButtonDpadDown = 0x221;
    public const ushort ButtonDpadLeft = 0x222;
    public const ushort ButtonDpadRight = 0x223;
    public const ushort ButtonGripLeft = 0x224;    // the upper back button, or the only one
    public const ushort ButtonGripRight = 0x225;
    public const ushort ButtonGripLeft2 = 0x226;
    public const ushort ButtonGripRight2 = 0x227;
    // Before the kernel had grip codes, hid-steam named a Deck's back buttons the first four of these and xpad an Elite
    // pad's paddles the next four.
    public const ushort ButtonHappy1 = 0x2C0;      // upper left
    public const ushort ButtonHappy2 = 0x2C1;      // upper right
    public const ushort ButtonHappy3 = 0x2C2;      // lower left
    public const ushort ButtonHappy4 = 0x2C3;      // lower right
    public const ushort ButtonHappy5 = 0x2C4;      // upper right
    public const ushort ButtonHappy6 = 0x2C5;      // lower right
    public const ushort ButtonHappy7 = 0x2C6;      // upper left
    public const ushort ButtonHappy8 = 0x2C7;      // lower left
    public const int KeyCount = 0x300;

    public const ushort AxisX = 0x00;
    public const ushort AxisY = 0x01;
    public const ushort AxisZ = 0x02;
    public const ushort AxisRightX = 0x03;
    public const ushort AxisRightY = 0x04;
    public const ushort AxisRightZ = 0x05;
    public const ushort AxisGas = 0x09;
    public const ushort AxisBrake = 0x0A;
    public const ushort AxisHat0X = 0x10;
    public const ushort AxisHat0Y = 0x11;
    public const ushort AxisHat1X = 0x12;          // the right shoulder
    public const ushort AxisHat1Y = 0x13;          // the left shoulder
    public const ushort AxisHat2X = 0x14;          // the right trigger
    public const ushort AxisHat2Y = 0x15;          // the left trigger
    public const int AxisCount = 0x40;
}
