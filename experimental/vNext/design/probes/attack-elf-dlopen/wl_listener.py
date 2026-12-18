# Can a Wayland listener (a function pointer into code) be replaced after it is set?
import ctypes, os, sys
wl = ctypes.CDLL("libwayland-client.so.0")
wl.wl_display_connect.restype = ctypes.c_void_p
wl.wl_display_connect.argtypes = [ctypes.c_char_p]
wl.wl_proxy_marshal_flags.restype = ctypes.c_void_p
wl.wl_proxy_add_listener.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p]
wl.wl_proxy_add_listener.restype = ctypes.c_int
wl.wl_proxy_get_version.argtypes = [ctypes.c_void_p]
wl.wl_proxy_get_version.restype = ctypes.c_uint32
disp = wl.wl_display_connect(None)
print("wayland_display=%s connected=%s" % (os.environ.get("WAYLAND_DISPLAY"), bool(disp)))
if not disp: sys.exit(1)
iface = ctypes.c_void_p.in_dll(wl, "wl_registry_interface")
iface_addr = ctypes.addressof(iface)
# wl_display_get_registry = marshal_flags(display, WL_DISPLAY_GET_REGISTRY=1, &wl_registry_interface, version, 0, NULL)
wl.wl_proxy_marshal_flags.argtypes = [ctypes.c_void_p, ctypes.c_uint32, ctypes.c_void_p, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p]
reg = wl.wl_proxy_marshal_flags(disp, 1, iface_addr, wl.wl_proxy_get_version(disp), 0, None)
CB = ctypes.CFUNCTYPE(None, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_uint32, ctypes.c_char_p, ctypes.c_uint32)
RM = ctypes.CFUNCTYPE(None, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_uint32)
class L(ctypes.Structure): _fields_ = [("g", CB), ("r", RM)]
old = L(CB(lambda *a: None), RM(lambda *a: None))
new = L(CB(lambda *a: None), RM(lambda *a: None))
r1 = wl.wl_proxy_add_listener(reg, ctypes.addressof(old), None)
r2 = wl.wl_proxy_add_listener(reg, ctypes.addressof(new), None)
print("first_add_listener=%d second_add_listener=%d (-1 = refused: a listener into old code cannot be re-pointed)" % (r1, r2))
