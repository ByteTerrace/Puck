#!/usr/bin/env python3
"""Records one scripted session on a Steam Deck, for DeckRecordingLawTests to replay.

Needs only Python 3 and the player's own permissions. README.md beside this file says how to start it and what each step
settles. The session moves on by itself; nothing has to be typed.

What it writes to the controller: the one setting that turns the motion sensors on, two trackpad pulses and one rumble
through the Deck's own Steam virtual pad in a Steam launch. Nothing else, and never while a menu step runs.

Serial numbers, Bluetooth addresses and Steam's controller handles are replaced before anything is stored.
"""

import argparse
import array
import configparser
import errno
import fcntl
import json
import os
import re
import select
import shutil
import struct
import subprocess
import sys
import termios
import time
import tty

EVENT = struct.Struct("llHHi")
EV_SYN, EV_KEY, EV_ABS, EV_FF = 0, 1, 3, 21
HID_STATE = 9
MOTION = slice(24, 36)
VARIABLES = (
    "SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD",
    "SDL_GAMECONTROLLER_IGNORE_DEVICES",
    "SDL_GAMECONTROLLER_IGNORE_DEVICES_EXCEPT",
    "SDL_GAMECONTROLLER_USE_BUTTON_LABELS",
    "SteamAppId",
    "SteamDeck",
    "SteamGameId",
    "SteamVirtualGamepadInfo",
    "XDG_CURRENT_DESKTOP",
    "XDG_SESSION_TYPE",
)
FOCUS_ATOMS = (
    "GAMESCOPE_FOCUSED_APP",
    "GAMESCOPE_FOCUSED_WINDOW",
    "GAMESCOPE_KEYBOARD_FOCUS_DISPLAY",
    "GAMESCOPE_MOUSE_FOCUS_DISPLAY",
)
# name, seconds, what to do, controls the raw stream must show, controls the virtual pad must show, whether a menu is open
STEPS = (
    ("rest", 4, "Hands off. Leave the Deck flat on a table.", [], [], False),
    ("buttons", 25, "Press each once: A, B, X, Y, D-pad up, right, down, left, L1, R1, L3, R3, View, Menu.",
     ["ButtonSouth", "ButtonEast", "ButtonWest", "ButtonNorth", "DpadUp", "DpadRight", "DpadDown", "DpadLeft", "LeftShoulder",
      "RightShoulder", "LeftStickPress", "RightStickPress", "Back", "Start"],
     ["ButtonSouth", "ButtonEast", "ButtonWest", "ButtonNorth", "DpadUp", "DpadRight", "DpadDown", "DpadLeft", "LeftShoulder",
      "RightShoulder", "LeftStickPress", "RightStickPress", "Back", "Start"], False),
    ("sticks", 15, "Roll both sticks around their edge, then pull L2 and R2 all the way.",
     ["LeftTriggerClick", "RightTriggerClick", "LeftStickTouch", "RightStickTouch"], [], False),
    ("deck", 20, "Press each once: L4, L5, R4, R5. Then slide across and click the left trackpad, then the right.",
     ["LeftUpperGrip", "LeftGrip", "RightUpperGrip", "RightGrip", "TouchpadLeft", "Touchpad"], [], False),
    ("turn", 10, "Turn the Deck a quarter turn to the left, flat on the table, and leave it there.", [], [], False),
    ("lift", 10, "Lift the far edge until the screen faces you, and hold it there.", [], [], False),
    ("steam-menu", 15, "Press the Steam button. In the menu: left stick down, D-pad down, R4. Press Steam again to close.",
     ["Guide"], [], True),
    ("quick-menu", 15, "Press the ... button. In the menu: left stick down, D-pad down, R4. Press ... again to close.",
     ["QuickAccess"], [], True),
    ("edge-menu", 15, "Swipe in from the left edge of the screen. In the menu: left stick down, R4. Press B to close.",
     [], [], True),
    ("layout", 30, "With the Puck layout chosen: L4, L5, R4, R5, click the right trackpad, then every item of the left "
     "trackpad's menu in turn.", [], [], False),
    ("suspend", 45, "Press the power button, count to five, press it again. Then press A and tilt the Deck.",
     ["ButtonSouth"], ["ButtonSouth"], False),
)
STEAM_INPUT_SETTING = r'"%s"\s*\{[^{}]*"UseSteamControllerConfig"\s*"(\d)"'
SHORT = ("rest", "buttons", "deck", "turn")


def request(direction, kind, number, size):
    return (direction << 30) | (size << 16) | (ord(kind) << 8) | number


def read(path, default=""):
    try:
        with open(path, encoding="utf-8", errors="replace") as source:
            return source.read().strip()
    except OSError:
        return default


class Session:
    def __init__(self, path, steam_input_off=False):
        self.file = open(path, "w", encoding="utf-8", newline="\n")
        self.start = time.monotonic()
        self.names = {}
        self.hid = {}
        self.events = {}
        self.deck_pad = None
        self.setting_id = None
        self.slot = None
        self.steam_input_off = steam_input_off
        self.last = {}
        self.focus = None
        self.focus_due = 0.0
        self.missing = False
        self.look_due = 0.0
        self.keys = sys.stdin.fileno() if sys.stdin.isatty() else None

    def write(self, kind, **fields):
        record = {"t": round((time.monotonic() - self.start) * 1000), "kind": kind, **fields}
        self.file.write(json.dumps(record, separators=(",", ":")) + "\n")
        self.file.flush()

    def alias(self, text, prefix):
        """The same stand-in for the same private text, all session."""
        if not text:
            return text
        return self.names.setdefault(text.lower(), f"{prefix}{sum(name.startswith(prefix) for name in self.names.values()) + 1}")

    def clean(self, text):
        """Replaces every Bluetooth address and Steam handle in a text."""
        text = re.sub(r"(?i)\b(?:[0-9a-f]{2}:){5}[0-9a-f]{2}\b", lambda match: self.alias(match.group(), "address-"), text)
        return re.sub(r"(?i)(?<=handle=)(?:0x[0-9a-f]+|[0-9]+)",
                      lambda match: f"0x{int(self.alias(match.group(), 'handle-')[7:]):016x}", text)

    def describe(self):
        """Every controller node, and which of them this user may open. Opens the Deck's own and Steam's pads."""
        for entry in sorted(os.listdir("/sys/class/hidraw")) if os.path.isdir("/sys/class/hidraw") else []:
            place = os.path.realpath(f"/sys/class/hidraw/{entry}")
            facts = dict(line.split("=", 1) for line in read(f"{place}/device/uevent").splitlines() if "=" in line)
            path = f"/dev/{entry}"
            try:
                with open(f"{place}/device/report_descriptor", "rb") as source:
                    descriptor = source.read().hex()
            except OSError:
                descriptor = ""
            self.write("hidraw", path=path, sysfs=self.clean(place), id=facts.get("HID_ID", ""), name=self.clean(facts.get("HID_NAME", "")),
                       unique=self.alias(facts.get("HID_UNIQ", ""), "serial-"), phys=self.clean(facts.get("HID_PHYS", "")),
                       descriptor=descriptor, read=os.access(path, os.R_OK), write=os.access(path, os.W_OK))
            if facts.get("HID_ID", "").upper().endswith("000028DE:00001205") and descriptor.startswith("06ffff0901"):
                self.open(path, self.hid)
        self.deck_pad = None
        for entry in sorted(os.listdir("/sys/class/input")) if os.path.isdir("/sys/class/input") else []:
            if not entry.startswith("event"):
                continue
            place = os.path.realpath(f"/sys/class/input/{entry}/device")
            path = f"/dev/input/{entry}"
            vendor, product = read(f"{place}/id/vendor"), read(f"{place}/id/product")
            if not vendor:
                continue  # it left while it was being read: hid-steam drops its own pad when the raw node is opened
            absolute = {}
            name = self.clean(read(f"{place}/name"))
            if (self.slot is not None and (vendor, product) == ("28de", "11ff")
                    and name.endswith(f"pad {self.slot}") and self.open(path, self.events)):
                self.deck_pad = path
                for axis in (0, 1, 2, 3, 4, 5, 16, 17):
                    info = array.array("i", [0] * 6)
                    try:
                        fcntl.ioctl(self.events[path], request(2, "E", 0x40 + axis, 24), info)
                        absolute[str(axis)] = list(info)
                    except OSError:
                        pass
            self.write("event", path=path, sysfs=self.clean(place), vendor=vendor, product=product, bus=read(f"{place}/id/bustype"),
                       name=name, unique=self.alias(read(f"{place}/uniq"), "serial-"),
                       phys=self.clean(read(f"{place}/phys")), key=read(f"{place}/capabilities/key"),
                       abs=read(f"{place}/capabilities/abs"), ff=read(f"{place}/capabilities/ff"), axes=absolute,
                       read=os.access(path, os.R_OK), write=os.access(path, os.W_OK))
        for path in list(self.events):
            if path != self.deck_pad:
                os.close(self.events.pop(path))

    def open(self, path, into):
        if path in into:
            return True
        for mode in (os.O_RDWR, os.O_RDONLY):
            try:
                into[path] = os.open(path, mode | os.O_NONBLOCK | os.O_CLOEXEC)
                return True
            except OSError as error:
                self.write("open-failed", path=path, mode="rw" if mode == os.O_RDWR else "r", errno=errno.errorcode.get(error.errno))
        return False

    def lose(self, path, devices, error):
        self.write("lost", path=path, errno=errno.errorcode.get(error.errno, str(error.errno)))
        os.close(devices.pop(path))
        self.missing = True

    def listing(self):
        path = os.environ.get("SteamVirtualGamepadInfo") or os.path.expanduser("~/.steam/steam/config/virtualgamepadinfo.txt")
        text = self.clean(read(path))
        self.write("listing", text=text)
        self.slot = None
        allowed = os.environ.get("SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD", "")
        if self.steam_input_off or not allowed or allowed.startswith("0") or allowed.lower() == "false":
            return
        pads = configparser.ConfigParser(interpolation=None, strict=False)
        try:
            pads.read_string(text)
            for section in pads.sections():
                if (section.startswith("slot ") and int(pads[section].get("VID", "0"), 0) == 0x28de
                        and int(pads[section].get("PID", "0"), 0) == 0x1205):
                    self.slot = int(section[5:])
                    return
        except (configparser.Error, ValueError):
            return

    def setting(self):
        """What Steam's settings file says about Steam Input for this game: 0 off, None when it says nothing."""
        steam = os.path.dirname(os.path.dirname(os.environ.get("SteamVirtualGamepadInfo", "")))
        files = []
        if steam and os.path.isdir(f"{steam}/userdata"):
            files = [f"{steam}/userdata/{account}/config/localconfig.vdf" for account in os.listdir(f"{steam}/userdata")]
        files = sorted(filter(os.path.isfile, files), key=os.path.getmtime)
        if not files:
            return None
        app_id = os.environ.get("SteamAppId", "")
        if not app_id or app_id == "0":
            game_id = os.environ.get("SteamGameId", "")
            if game_id.isdigit() and int(game_id) > 0xFFFFFFFF:
                app_id = str(int(game_id) >> 32)
            elif game_id and game_id != "0":
                app_id = game_id
        candidates = [app_id] if app_id else []
        if app_id.isdigit() and int(app_id) >= 0x80000000:
            candidates.append(str(int(app_id) - 0x100000000))
        text = read(files[-1])
        for candidate in candidates:
            found = re.search(STEAM_INPUT_SETTING % re.escape(candidate), text)
            if found:
                self.setting_id = candidate
                return found.group(1)
        return None

    def feature(self, what, report):
        """One of the writes SteamSharedWrites allows."""
        for path, descriptor in self.hid.items():
            buffer = bytearray(report + bytes(65 - len(report)))
            try:
                fcntl.ioctl(descriptor, request(3, "H", 0x06, len(buffer)), buffer)
                self.write("write", what=what, path=path, ok=True)
            except OSError as error:
                self.write("write", what=what, path=path, ok=False, errno=errno.errorcode.get(error.errno))

    def rumble(self):
        if self.deck_pad in self.events:
            path = self.deck_pad
            descriptor = self.events[path]
            effect = bytearray(48)
            struct.pack_into("<Hh", effect, 0, 0x50, -1)
            struct.pack_into("<H", effect, 10, 600)
            struct.pack_into("<HH", effect, 16, 0xFFFF, 0xFFFF)
            try:
                fcntl.ioctl(descriptor, request(1, "E", 0x80, len(effect)), effect)
                os.write(descriptor, EVENT.pack(0, 0, EV_FF, struct.unpack_from("<h", effect, 2)[0], 1))
                self.write("write", what="rumble", path=path, ok=True)
            except OSError as error:
                self.write("write", what="rumble", path=path, ok=False, errno=errno.errorcode.get(error.errno))

    def watch_focus(self):
        if time.monotonic() < self.focus_due or not os.environ.get("DISPLAY") or not shutil.which("xprop"):
            return
        self.focus_due = time.monotonic() + 0.25
        try:
            text = subprocess.run(["xprop", "-root", *FOCUS_ATOMS], capture_output=True, text=True, timeout=2).stdout
        except (OSError, subprocess.SubprocessError):
            return
        focus = [line for line in text.splitlines() if "not found" not in line]
        if focus != self.focus:
            self.focus = focus
            self.write("focus", atoms=focus)

    def take(self, seconds):
        """Records everything that arrives for a while."""
        motion = None
        deadline = time.monotonic() + seconds
        while (left := deadline - time.monotonic()) > 0:
            self.watch_focus()
            if self.missing and time.monotonic() >= self.look_due:
                self.look_due = time.monotonic() + 0.5
                self.listing()
                self.describe()
                self.missing = not self.hid or (self.slot is not None and not self.events)
            descriptors = {**{fd: (path, self.hid) for path, fd in self.hid.items()},
                           **{fd: (path, self.events) for path, fd in self.events.items()}}
            waiting = list(descriptors) + ([self.keys] if self.keys is not None else [])
            ready, _, _ = select.select(waiting, [], [], min(left, 0.25))
            for descriptor in ready:
                if descriptor == self.keys:
                    self.write("typed", text=os.read(descriptor, 256).decode("utf-8", "replace"))
                    continue
                path, devices = descriptors[descriptor]
                try:
                    data = os.read(descriptor, 64 if devices is self.hid else EVENT.size * 64)
                except BlockingIOError:
                    continue
                except OSError as error:
                    self.lose(path, devices, error)
                    continue
                if not data:
                    self.lose(path, devices, OSError(errno.ENODEV, "device closed"))
                elif devices is self.events:
                    for offset in range(0, len(data), EVENT.size):
                        _, _, kind, code, value = EVENT.unpack_from(data, offset)
                        self.write("pad", path=path, deck=path == self.deck_pad, type=kind, code=code, value=value)
                elif len(data) >= 60 and data[2] == HID_STATE:
                    motion = any(data[MOTION])
                    # Every change of a button, and otherwise one report in eight: 32 ms apart.
                    previous = self.last.get(path)
                    if previous is None or data[8:16] != previous[0] or previous[1] >= 7:
                        self.write("hid", path=path, data=data.hex())
                        self.last[path] = (data[8:16], 0)
                    else:
                        self.last[path] = (previous[0], previous[1] + 1)
                else:
                    self.write("hid", path=path, data=data.hex())
        return motion


def show(text):
    sys.stdout.write("\x1b[2J\x1b[H" + text.replace("\n", "\r\n") + "\r\n")
    sys.stdout.flush()


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("output", nargs="?", default=os.path.expanduser(f"~/puck-deck-{time.strftime('%Y%m%d-%H%M%S')}.jsonl"))
    parser.add_argument("--short", action="store_true", help="only the steps that differ in Desktop Mode")
    parser.add_argument("--steam-input-off", action="store_true", help="the short session, with Steam Input turned off for this shortcut")
    parser.add_argument("--pace", type=float, default=1.0, help="multiplies every step's time")
    arguments = parser.parse_args()
    arguments.short |= arguments.steam_input_off
    session = Session(arguments.output, arguments.steam_input_off)
    restore = None
    if session.keys is not None:
        restore = termios.tcgetattr(session.keys)
        tty.setraw(session.keys)
        sys.stdout.write("\x1b[?1000h\x1b[?1006h")  # the terminal types mouse presses and the wheel too
    try:
        board = read("/sys/class/dmi/id/board_name")
        setting = session.setting()
        session.write("session", format=1, source="hardware" if board in ("Jupiter", "Galileo") else "rehearsal", short=arguments.short,
                      steam_input_off=arguments.steam_input_off, steam_input_setting=setting, setting_id=session.setting_id,
                      kernel=os.uname().release, board=board, system=read("/etc/os-release"),
                      variables={name: session.clean(os.environ[name]) for name in VARIABLES if name in os.environ})
        # Steam can wait for the controller to speak before it assigns the virtual slot.
        if not arguments.steam_input_off and os.environ.get("SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD"):
            show("Press and release A to wake the Deck's Steam pad, then put the Deck flat on a table.")
            time.sleep(5 * arguments.pace)
        session.listing()
        session.describe()
        for name, seconds, text, raw, pad, menu in STEPS:
            if arguments.short and name not in SHORT:
                continue
            seconds *= arguments.pace
            show(f"Puck Deck session: {name}\n\n{text}\n\n({seconds:.0f} seconds)")
            session.write("step", name=name, raw=raw, pad=pad, menu=menu)
            motion = session.take(seconds)
            if name == "rest" and session.hid:
                if motion is False:
                    session.feature("enable-motion", bytes([0, 0x87, 3, 0x30, 0x18, 0]))
                    session.write("motion-enabled", works=session.take(3))
                else:
                    session.write("motion-was-on", on=motion)
            if name == "deck":
                for side, what in ((1, "left"), (0, "right")):
                    show(f"A buzz under the {what} trackpad. Press A if you felt it there, B if not.")
                    session.write("step", name=f"pulse-{what}", raw=[], pad=[], menu=False)
                    session.feature(f"pulse-{what}", bytes([0, 0x8F, 8, side, 0x10, 0x27, 0x10, 0x27, 20, 0, 0]))
                    session.take(4 * arguments.pace)
                if session.slot is not None:
                    show("The whole Deck shakes. Press A if it did, B if not.")
                    session.write("step", name="rumble", raw=[], pad=[], menu=False)
                    session.rumble()
                    session.take(4 * arguments.pace)
            if name == "suspend":
                session.listing()
                session.describe()
                session.write("step", name="after-suspend", raw=[], pad=[], menu=False)
                motion = session.take(3)
                session.write("motion-after-suspend", on=motion)
                if motion is False:
                    session.feature("enable-motion", bytes([0, 0x87, 3, 0x30, 0x18, 0]))
                    session.write("motion-enabled", works=session.take(3))
        session.write("end")
        show(f"Done. The recording is {arguments.output}")
        time.sleep(4 * arguments.pace)
    finally:
        if restore is not None:
            sys.stdout.write("\x1b[?1000l\x1b[?1006l")
            termios.tcsetattr(session.keys, termios.TCSADRAIN, restore)
    print(arguments.output)


if __name__ == "__main__":
    main()
