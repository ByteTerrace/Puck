# Shokado comparison

Use upstream's single-header generator and host callbacks for the experiment. Link the C API
directly so the timings can exclude parsing a second language. Use the existing vNext
spirv-emit and attack-gpu probes as controls, SPIRV-Tools as the independent validator and
VK_KHR_pipeline_executable_properties for driver feedback. Keep all upstream code under out/.
See [report.md](report.md) for commands, sources and results.

## Repeat the compiler experiment

From this directory on the 4070, PowerShell 7. Use `puck lease load` and `puck lease list` before each heavy
step and start with at least 12 GB free. The probes are standalone file apps. Use the repo SDK 11.0.101 in
Release. The build flag below leaves the old engine's code-style rules out of the standalone experiments.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
./fetch.ps1
Measure-Command { puck lease build --holder vnext-shokado -- cmd.exe /d /c "$PWD\build.cmd" }
Measure-Command { puck lease build --holder vnext-shokado -- wsl.exe --cd "$PWD" --exec sh build.sh }
Get-Item out/bento.h,out/probe.dll,out/libprobe.so | Select-Object Name,Length
puck lease build --holder vnext-shokado -- dotnet build "$PWD/shaders.cs" -c Release -p:EnforceCodeStyleInBuild=false -o "$PWD/out"
puck lease build --holder vnext-shokado -- dotnet build "$PWD/compute.cs" -c Release -p:EnforceCodeStyleInBuild=false -o "$PWD/out"
puck lease build --holder vnext-shokado -- dotnet build "$PWD/aco.cs" -c Release -p:EnforceCodeStyleInBuild=false -o "$PWD/out"
puck lease build --holder vnext-shokado -- dotnet build "$PWD/../claude/probes/spirv-emit/spirv.cs" -c Release -p:EnforceCodeStyleInBuild=false -o "$PWD/out/ref"
puck lease build --holder vnext-shokado -- dotnet build "$PWD/../claude/probes/attack-gpu/gpu.cs" -c Release -p:EnforceCodeStyleInBuild=false -o "$PWD/out/gpu"
puck lease build --holder vnext-shokado -- cmd.exe /d /c "$PWD\build.cmd" dxcheck
foreach ($i in 1..3) {
    dotnet out/ref/spirv.dll out/ours
    dotnet out/compute.dll
    dotnet out/shaders.dll
}
foreach ($dir in 'ours','raw','opt') { ./check.ps1 "out/$dir" }
./controls.ps1
out/dxcheck.exe out/dxil/shape.vert.dxil out/dxil/shape.frag.dxil out/dxil/shape.comp.dxil
```

`fetch.ps1` runs the Python command behind upstream `make unified` (Makefile lines 198–207).
The header includes both Shokado and Bento. The release DLL/SO includes that translation unit,
upstream's CLI host callbacks and [our bridge](bridge.c). The two platforms export the same C API.
The Windows script initializes VS 18 Enterprise x64. It also builds the independent [DXIL check](dxcheck.cpp)
when passed `dxcheck`, using the Vulkan SDK headers, import library and dxcompiler.dll on PATH.
The MSVC C4116 warnings originate in upstream's type macros. Native build timings exclude checkout,
header generation, the .NET builds and the DXIL check.

WSL has SDK 10.0.114. Use the portable assembly above with the Linux x64 .NET 11.0.1 runtime.
This downloads the official runtime under ignored output and verifies its published SHA-512.

```powershell
$meta = Invoke-RestMethod https://builds.dotnet.microsoft.com/dotnet/release-metadata/11.0/releases.json
$file = ($meta.releases.runtime | Where-Object version -eq '11.0.1').files |
    Where-Object { $_.rid -eq 'linux-x64' -and $_.name -like 'dotnet-runtime*' }
Invoke-WebRequest $file.url -OutFile out/linux.tar.gz
if ((Get-FileHash out/linux.tar.gz -Algorithm SHA512).Hash -ne $file.hash) { throw 'runtime digest' }
New-Item -ItemType Directory -Force out/linux | Out-Null
tar -xzf out/linux.tar.gz -C out/linux
wsl.exe --cd "$PWD" --exec sh -c 'cd out && ./linux/dotnet shaders.dll && sha256sum out/*/*.spv && ldd libprobe.so'
wsl.exe --cd "$PWD" --exec sh -c 'cd out && ./linux/dotnet ref/spirv.dll out/ours && ./linux/dotnet compute.dll && ./linux/dotnet shaders.dll && sha256sum out/*/*.spv'
./check.ps1 out/out/ours
./check.ps1 out/out/opt
./check.ps1 out/out/raw
```

## Compare the pipelines on the 4070

Use a fresh shell from this directory. `attack-gpu` gets the complete pairs. The statistics experiment
holds the direct vertex fixed. It checks every Vulkan result, captures statistics and requests internal
representations, retaining the latter under `out/reps`. It creates pipelines without drawing or dispatching.

```powershell
$env:VK_INSTANCE_LAYERS = 'VK_LAYER_KHRONOS_validation'
$env:VK_LOADER_DEBUG = 'layer'
puck lease gpu --holder vnext-shokado -- dotnet "$PWD/out/aco.dll" "$PWD/fixtures" 0
$env:VK_LOADER_DEBUG = $null
puck lease gpu --holder vnext-shokado -- dotnet "$PWD/out/gpu/gpu.dll" "$PWD/out/opt" 0
puck lease gpu --holder vnext-shokado -- dotnet "$PWD/out/gpu/gpu.dll" "$PWD/out/ours" 0
$env:VK_INSTANCE_LAYERS = $null
puck lease gpu --holder vnext-shokado -- dotnet "$PWD/out/aco.dll" "$PWD/fixtures" 0
```

The [peer commands](report.md#peer-checks) use only the committed fixtures and C#.
The two deliberately unsafe compiler controls are offline only and are absent from the fixtures.
