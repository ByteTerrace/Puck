"""What does a thread lose while another one waits on the same core? Linux, x86-64.

as -o out/measuring/beside.o design/measuring/waiting/beside.s
ld -shared -z noexecstack -o out/measuring/beside.so out/measuring/beside.o
python3 design/measuring/waiting/beside.py out/measuring/beside.so 4 5
"""
import ctypes, os, sys, threading, time

lib = ctypes.CDLL(os.path.abspath(sys.argv[1]))
# Two threads of one core, as /sys/devices/system/cpu/cpu4/topology/thread_siblings_list says.
here, there = int(sys.argv[2]), int(sys.argv[3])
waits = ("wait_none", "wait_old", "wait_wide", "wait_pause")
works = (("work_alu", 20_000_000), ("work_vec", 20_000_000), ("work_div", 5_000_000))
for name in waits:
    getattr(lib, name).argtypes = [ctypes.c_void_p]
    getattr(lib, name).restype = ctypes.c_uint64
for name in [w for w, _ in works] + ["cost_pause"]:
    getattr(lib, name).argtypes = [ctypes.c_uint64]
    getattr(lib, name).restype = ctypes.c_uint64
flag = (ctypes.c_uint64 * 64)()


def beside(wait, work, turns):
    flag[8] = 0
    up = threading.Event()

    def run():
        os.sched_setaffinity(0, {there})
        up.set()
        getattr(lib, wait)(ctypes.byref(flag, 64))

    other = threading.Thread(target=run) if wait else None
    if other:
        other.start()
        up.wait()
        time.sleep(0.002)
    taken = getattr(lib, work)(turns)
    flag[8] = 1
    if other:
        other.join()
    return taken / turns


os.sched_setaffinity(0, {here})
lib.work_alu(300_000_000)
print("one pause: %.1f counts" % (lib.cost_pause(1_000_000) / 16e6))
for work, turns in works:
    alone = None
    for wait in (None,) + waits:
        all_of = sorted(beside(wait, work, turns) for _ in range(7))
        alone = alone or all_of[3]
        print("%s %-10s %8.3f counts a turn (%.3f to %.3f), %+.0f %%"
              % (work, wait or "alone", all_of[3], all_of[0], all_of[-1], 100 * (all_of[3] / alone - 1)), flush=True)
