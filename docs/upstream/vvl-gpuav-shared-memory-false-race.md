# GPU-assisted validation reports a race between two workgroups' shared memory

## What breaks

With the Khronos validation layer's GPU-assisted validation (`--debug-layers full`), every frame on RADV reports
a data race on the `groupshared` array `cameraSampleSky` in `sdf-probe-camera-sample-rays`:
"A data race was detected on the shared memory variable "cameraSampleSky" in local invocation index 0 while
performing a store operation. (Likely against local invocation index 0)". The other access is an `OpLoad` through
the same pointer as the reported `OpStore`, at global invocation (32, 0, 0), which is lane 0 of the second workgroup.

It is a suspected false positive. In the kernel (`sdf-probe-camera-sample-stage.hlsli`) every lane writes and
reads only its own slots of `cameraSampleSky` (index `axis * SDF_PROBE_GROUP_SIZE + lane`), and the one read of other
lanes' slots, lane 0's reduction at the end, follows a group barrier. A race "against" the same local index can
only pair two workgroups, and shared memory is private to a workgroup, so the layer appears to track shared memory
across workgroups. Moving the per-texel `+=` into registers, so the loop no longer reads and writes the array,
does not silence it.

A second report in the same run, on `sdfReflectTileSurvey` in `sdf-world-views-reflections-tiles`, was a real race
(plain reads beside another lane's atomics with no barrier between) and Puck fixed it.

## Where

- The Khronos validation layer 1.4.350 (`VK_LAYER_KHRONOS_validation`), GPU-assisted validation with its shared
  memory race detection, as `--debug-layers full` enables it.
- RADV, Mesa 26.2.0-devel `git-794b26a23d`, AMD NAVI33.

## Reproduction

Boot the Gallery with `--debug-layers full` on Vulkan and read the `[vulkan-debug]` errors: the report appears
within the first frames that run `sdf-probe-camera-sample-rays`. A minimal kernel would need two workgroups, each
writing its lanes' own slots of a `groupshared` array and one lane reducing them after a barrier; that reduction is
not yet made.

## What Puck does about it

Nothing: the kernel is correct as written. A Puck run under `--debug-layers full` reads past this report.

## Report

Not filed: filing is the owner's call. A minimal kernel should come first.
