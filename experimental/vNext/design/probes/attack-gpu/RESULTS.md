# Resource admission and graphics pipeline

On `b34ae4566a6e4ced976593965a3c70b30d4376d9`, from `design/probes`. Ryzen 7 7800X3D, Windows 11 26300 SDK 11.0.101, WSL2 Ubuntu 24.04.4 SDK 10.0.114. Shared PC, GPU idle and CPU 2–8% at nearby admission checks. Build and GPU leases separate.

```powershell
puck lease build --holder vnext-attack-claude -- dotnet build attack-gpu/gpu.cs -c Release -o attack-gpu/bin/win
$env:VK_INSTANCE_LAYERS="VK_LAYER_KHRONOS_validation"
puck lease gpu --holder vnext-attack-claude -- dotnet attack-gpu/bin/win/gpu.dll
$env:VK_INSTANCE_LAYERS=$null
puck lease gpu --holder vnext-attack-claude -- dotnet attack-gpu/bin/win/gpu.dll
puck lease build --holder vnext-attack-claude -- wsl.exe --exec sh -c 'd=$PWD; cd /tmp; dotnet build "$d/attack-gpu/gpu.cs" -c Release -o "$d/attack-gpu/bin/linux"'
puck lease gpu --holder vnext-attack-claude -- wsl.exe --exec env VK_DRIVER_FILES=/usr/share/vulkan/icd.d/lvp_icd.json dotnet attack-gpu/bin/linux/gpu.dll
```

Fresh shell per platform. The first validation run on `8eae50d619` reported VUID 00749 on my raster state. `b34ae4566a` corrected the offset. Validation then reported no errors. No dependencies beyond the SDK for this build. Validation layers only for testing.

Optimal 2D RGBA8_UNORM color attachment, one mip, layer and sample. Bytes from `vkGetImageMemoryRequirements` before binding.

| Extent | Raw | NVIDIA 4070, driver 0x9B4BC000 | Mesa llvmpipe LLVM 20.1.2, driver 0x6402008 |
|---|---:|---:|---:|
| 1×1 | 4 | 512 | 256 |
| 511×513 | 1,048,572 | 1,310,720 | 1,056,768 |
| 512×512 | 1,048,576 | 1,048,576 | 1,048,576 |
| Alignment | | 1024 | 64 |
| Memory type mask | | 3 | 1 |

Both original SPIR-V blobs, 32-byte vertex and fragment push range, triangle list, 512² viewport, dynamic rendering. All calls succeeded. Milliseconds per `vkCreateGraphicsPipelines` in order, first then ten identical recreations, no explicit cache. Driver caches may persist across processes. No command submission, rendering, WSI, wall-to-pixel latency or GPU allocation peak measured.

```text
4070 validation  15.3536 0.1467 0.0742 0.0637 0.0638 0.0555 0.0702 0.0565 0.0625 0.0656 0.0557
4070              0.2460 0.0618 0.0468 0.0442 0.0439 0.0435 0.0437 0.0439 0.0435 0.0433 0.0433
WSL llvmpipe      0.2851 0.1650 0.1163 0.0995 0.1043 0.1269 0.1062 0.1013 0.0965 0.0925 0.0958
```

WSL loaded `libvulkan.so.1.3.275`, `libvulkan_lvp.so` and `libxcb.so.1.1.0`. See [native ELF test](../attack-elf/RESULTS.md) for dependencies isolated from the .NET harness. To repeat on native Linux with an SDK, use the Linux build and run commands locally without the WSL wrapper or driver override. Pass `spirv-emit/out 1` if RADV is device 1.
