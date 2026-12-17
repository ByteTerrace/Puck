#!/usr/bin/env python3
"""Plays a Steam Deck and its player for deck_session.py, on any Linux kernel that offers /dev/uhid and /dev/uinput.

The kernel, its nodes and its drivers are real; the reports follow SDL's and Linux's description of the Deck, and the
player follows each step the session writes to its recording. It shows that the session works before anyone is asked to
sit down with a Deck, and gives the replay laws a recording to hold until a real one takes its place.

    python3 rehearse_deck.py recording.jsonl --pace 0.2
"""

import argparse
import fcntl
import json
import os
import select
import struct
import subprocess
import sys
import threading
import time

DESCRIPTOR = bytes.fromhex("06ffff0901a1010902090315 0026ff00750895408102 090609071500 26ff00750895 40b102c0")
LISTING = "/tmp/rehearsal/virtualgamepadinfo.txt"
EVENT = struct.Struct("llHHi")
RAW = {
    "ButtonSouth": 1 << 7, "ButtonEast": 1 << 5, "ButtonWest": 1 << 6, "ButtonNorth": 1 << 4, "DpadUp": 1 << 8, "DpadRight": 1 << 9,
    "DpadDown": 1 << 11, "DpadLeft": 1 << 10, "LeftShoulder": 1 << 3, "RightShoulder": 1 << 2, "LeftStickPress": 1 << 22,
    "RightStickPress": 1 << 26, "Back": 1 << 12, "Start": 1 << 14, "Guide": 1 << 13, "QuickAccess": 1 << 50, "LeftGrip": 1 << 15,
    "RightGrip": 1 << 16, "LeftUpperGrip": 1 << 41, "RightUpperGrip": 1 << 42, "TouchpadLeft": 1 << 17, "Touchpad": 1 << 18,
    "LeftTriggerClick": 1 << 1, "RightTriggerClick": 1 << 0, "LeftStickTouch": 1 << 46, "RightStickTouch": 1 << 47,
}
PAD = {  # what Steam sends for each control: a key, or a hat's axis and side
    "ButtonSouth": (1, 0x130, 1), "ButtonEast": (1, 0x131, 1), "ButtonWest": (1, 0x133, 1), "ButtonNorth": (1, 0x134, 1),
    "LeftShoulder": (1, 0x136, 1), "RightShoulder": (1, 0x137, 1), "Back": (1, 0x13A, 1), "Start": (1, 0x13B, 1),
    "LeftStickPress": (1, 0x13D, 1), "RightStickPress": (1, 0x13E, 1), "DpadUp": (3, 17, -1), "DpadDown": (3, 17, 1),
    "DpadLeft": (3, 16, -1), "DpadRight": (3, 16, 1),
}


def request(direction, number, size):
    return (direction << 30) | (size << 16) | (ord("U") << 8) | number


class SteamPad:
    def __init__(self):
        self.fd = os.open("/dev/uinput", os.O_RDWR | os.O_CLOEXEC)
        for kind in (1, 3, 21):
            fcntl.ioctl(self.fd, request(1, 100, 4), kind)
        for key in (0x130, 0x131, 0x133, 0x134, 0x136, 0x137, 0x13A, 0x13B, 0x13C, 0x13D, 0x13E):
            fcntl.ioctl(self.fd, request(1, 101, 4), key)
        fcntl.ioctl(self.fd, request(1, 107, 4), 0x50)
        for axis in (0, 1, 2, 3, 4, 5, 16, 17):
            low, high = (0, 255) if axis in (2, 5) else (-1, 1) if axis >= 16 else (-32768, 32767)
            fcntl.ioctl(self.fd, request(1, 103, 4), axis)
            fcntl.ioctl(self.fd, request(1, 4, 28), struct.pack("<Hxxiiiiii", axis, 0, low, high, 0, 0, 0))
        fcntl.ioctl(self.fd, request(1, 3, 92), struct.pack("<HHHH80sI", 3, 0x28DE, 0x11FF, 1, b"Microsoft X-Box 360 pad 0", 16))
        fcntl.ioctl(self.fd, request(0, 1, 0))
        threading.Thread(target=self.answer, daemon=True).start()

    def answer(self):
        while True:
            _, _, kind, code, value = EVENT.unpack(os.read(self.fd, EVENT.size))
            if kind == 0x0101:  # the kernel waits for this before a game's rumble call returns
                size, begin = (104, 200) if code == 1 else (12, 202)
                buffer = bytearray(size)
                struct.pack_into("<I", buffer, 0, value)
                fcntl.ioctl(self.fd, request(3, begin, size), buffer)
                fcntl.ioctl(self.fd, request(1, begin + 1, size), buffer)

    def send(self, kind, code, value):
        os.write(self.fd, EVENT.pack(0, 0, kind, code, value) + EVENT.pack(0, 0, 0, 0, 0))


class Deck:
    def __init__(self):
        self.lock = threading.Lock()
        self.fd = None
        self.packet = 0
        self.buttons = 0
        self.gyro = (0, 0, 0)
        self.stick = (0, 0)
        self.sensors = False
        threading.Thread(target=self.stream, daemon=True).start()

    def appear(self):
        fd = os.open("/dev/uhid", os.O_RDWR | os.O_CLOEXEC)
        os.write(fd, struct.pack("<I128s64s64sHHIIII4096s", 11, b"Valve Software Steam Controller", b"rehearsal/input2",
                                 b"1234567890ABCDE", len(DESCRIPTOR), 3, 0x28DE, 0x1205, 0x110, 0, DESCRIPTOR))
        with self.lock:
            self.fd, self.sensors = fd, False
        threading.Thread(target=self.answer, args=(fd,), daemon=True).start()

    def vanish(self):
        with self.lock:
            os.write(self.fd, struct.pack("<I", 1))
            self.fd = None

    def answer(self, fd):
        try:
            while True:
                message = os.read(fd, 4380)
                kind, identity = struct.unpack_from("<II", message)
                if kind == 13:
                    body = message[12:12 + struct.unpack_from("<H", message, 10)[0]].lstrip(b"\0")
                    if body[:4] == b"\x87\x03\x30\x18":
                        self.sensors = True
                    os.write(fd, struct.pack("<IIH", 14, identity, 0))
                elif kind == 9:
                    os.write(fd, struct.pack("<IIHH", 10, identity, 5, 0))
        except OSError:
            pass

    def stream(self):
        while True:
            time.sleep(0.004)
            with self.lock:
                self.packet += 1
                if self.fd is None:
                    continue
                motion = (0, 0, 16384, *self.gyro) if self.sensors else (0,) * 6
                report = struct.pack("<BBBBIQhhhh6h4hHHhhhhHH", 1, 0, 9, 64, self.packet, self.buttons, 0, 0, 0, 0, *motion, 0, 0, 0, 0,
                                     0, 0, *self.stick, 0, 0, 0, 0)
                try:
                    os.write(self.fd, struct.pack("<IH", 12, 64) + report.ljust(64, b"\0"))
                except OSError:
                    pass


def press(deck, name, pad=None, seconds=0.05):
    deck.buttons |= RAW[name]
    if pad and name in PAD:
        pad.send(*PAD[name])
    time.sleep(seconds)
    deck.buttons &= ~RAW[name]
    if pad and name in PAD:
        pad.send(PAD[name][0], PAD[name][1], 0)
    time.sleep(seconds / 2)


def turn(deck, axis, degrees, seconds):
    rate = [0, 0, 0]
    rate[axis] = round(degrees / seconds * 16.384)
    deck.gyro = tuple(rate)
    time.sleep(seconds)
    deck.gyro = (0, 0, 0)


def play(step, deck, pad, pace):
    name = step["name"]
    if name in ("buttons", "sticks", "deck"):
        for control in step["raw"]:
            press(deck, control, pad if control in step["pad"] else None)
    elif name in ("turn", "lift"):
        turn(deck, 2 if name == "turn" else 0, 90, 5 * pace)
    elif name.endswith("-menu"):
        opens = {"steam-menu": "Guide", "quick-menu": "QuickAccess"}.get(name)
        deck.gyro = (300, 0, 0)
        if opens:
            press(deck, opens)
        time.sleep(1.2 * pace)
        deck.stick = (0, -32768)
        press(deck, "RightUpperGrip")
        press(deck, "DpadDown")
        deck.stick = (0, 0)
        if opens:
            press(deck, opens)
        deck.gyro = (0, 0, 0)
    elif name.startswith("pulse-") or name == "rumble":
        press(deck, "ButtonSouth", pad)
    elif name == "suspend":
        deck.vanish()
        time.sleep(2 * pace)
        deck.appear()
        time.sleep(1.5)  # the screen comes back before a hand does
        press(deck, "ButtonSouth", pad, 0.2)


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("output")
    parser.add_argument("--pace", type=float, default=0.2)
    arguments = parser.parse_args()
    os.makedirs(os.path.dirname(LISTING), exist_ok=True)
    with open(LISTING, "w", encoding="utf-8") as listing:
        listing.write("[slot 0]\nname=#SettingsController_SteamController\nVID=0x28de\nPID=0x1205\nhandle=0x000000ff00000001\ntype=steam\n")
    deck, pad = Deck(), SteamPad()
    deck.appear()
    time.sleep(1)
    environment = dict(os.environ, SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD="1", SteamVirtualGamepadInfo=LISTING, SteamAppId="1",
                       SteamGameId="1", SDL_GAMECONTROLLER_IGNORE_DEVICES="0x28de/0x1205,0x045e/0x028e")
    session = subprocess.Popen([sys.executable, os.path.join(os.path.dirname(os.path.abspath(__file__)), "deck_session.py"),
                                arguments.output, "--pace", str(arguments.pace)], env=environment, stdin=subprocess.DEVNULL)
    while not os.path.exists(arguments.output):
        time.sleep(0.05)
    with open(arguments.output, encoding="utf-8") as recording:
        partial = ""
        while session.poll() is None:
            partial += recording.readline()
            if not partial.endswith("\n"):
                select.select([], [], [], 0.01)
                continue
            record, partial = json.loads(partial), ""
            if record["kind"] == "step":
                play(record, deck, pad, arguments.pace)
    sys.exit(session.returncode)


if __name__ == "__main__":
    main()
