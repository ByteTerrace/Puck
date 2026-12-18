# Dynamic ELF through driver discovery and worker entry

At `9cb38afd60c697dd41e494855b5a3626144e05b6`. From `design/probes` on Windows, WSL2 Ubuntu 24.04.4, glibc 2.39. Python rewrites a separate copy of the original fixture with a different entry body and constants. The interpreter, libc dependency, import relocations and direct entry without `__libc_start_main` are unchanged. On native SteamOS run the commands inside WSL's wrapper directly, dropping the software driver override.

```powershell
puck lease build --holder vnext-attack-claude -- wsl.exe --exec python3 attack-elf/loader.py
puck lease gpu --holder vnext-attack-claude -- wsl.exe --exec sh -c 'ulimit -c 0; VK_DRIVER_FILES=/usr/share/vulkan/icd.d/lvp_icd.json LD_DEBUG=libs ./attack-elf/obj/loader >attack-elf/obj/values 2>attack-elf/obj/libs; echo exit=$?; od -An -tu4 attack-elf/obj/values; grep "calling init:" attack-elf/obj/libs'
```

`d183b311f5` failed with 139. My test passed the contents of an empty output slot to `pthread_create`, fixed to pass its address in `9cb38afd60`. On rerun, exit 0, stdout as three u32 values was `1 8 8096`. That means one physical device enumerated, emitted pthread entry RSP mod 16 equal to 8, MXCSR 0x1FA0. The callback stored those values through RDI. XCB loaded and `xcb_connect` resolved. No connection or window was requested. The Vulkan loader exports were resolved directly for this experiment.

Observed initializers from the native process (includes implicit layer and transitive dependencies, not a portable requirement list)

```text
ld-linux-x86-64.so.2 libc.so.6 libmd.so.0 libbsd.so.0 libXdmcp.so.6 libXau.so.6
libxcb.so.1 libm.so.6 libvulkan.so.1 libicudata.so.74 liblzma.so.5 libgcc_s.so.1
libstdc++.so.6 libicuuc.so.74 libtinfo.so.6 libz.so.1 libxml2.so.2 libedit.so.2
libffi.so.8 libwayland-client.so.0 libxshmfence.so.1 libxcb-shm.so.0 libxcb-sync.so.1
libxcb-xfixes.so.0 libxcb-present.so.0 libxcb-dri3.so.0 libX11-xcb.so.1 libxcb-randr.so.0
libexpat.so.1 libdrm.so.2 libzstd.so.1 libLLVM.so.20.1 libvulkan_lvp.so
libVkLayer_MESA_device_select.so
```
