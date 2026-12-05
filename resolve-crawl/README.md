# Resolve crawl: kernel variants for the ISA comparison

Scratch branch; never lands. Each `.comp.hlsl` is a drop-in replacement for
`src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-resolve.comp.hlsl` at this branch's
base (the resolve leap), loaded with `world.shaders.reload`.

| File | 2060 D3D12 (far-disclosure lab, 16 presented frames) |
| --- | --- |
| `clean.comp.hlsl` (the kernel before the leap) | clean: 887 and 1,227 px with a luma range over 40 |
| `clean-stores-reordered.comp.hlsl` (tile stores moved last) | clean: 479 px |
| `equivalent-crawls.comp.hlsl` (the leap with every semantic change reverted) | crawls: 16,290 px; history rejected everywhere |

The `.dxil.txt` listings come from `dxc -Wno-ignored-attributes -enable-16bit-types -O3
-T cs_6_6 -E CSMain`, using the Vulkan SDK 1.4.363.1 dxc. They have the same
operation counts and differ only in the order and placement of the tile fill's
loads and stores.
