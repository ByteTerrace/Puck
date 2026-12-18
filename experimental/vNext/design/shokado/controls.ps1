# Offline only. Never submit the two deliberately invalid access patterns.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
foreach ($name in 'alias','range') {
    $path = "out/$name.spv"
    spirv-val --target-env vulkan1.3 $path
    spirv-dis --no-header $path | Select-String 'OpIAdd|OpCompositeExtract|OpAccessChain|OpStore'
}
foreach ($stage in 'vert','frag','comp') {
    foreach ($target in 'dxil','air') {
        $path = "out/$target/shape.$stage.$target"
        $magic = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes("$PWD/$path"),0,4)
        if ($magic -ne @{dxil='DXBC';air='MTLB'}[$target]) { throw "$path magic $magic" }
        "$path $magic $((Get-Item $path).Length) B"
        if ($target -eq 'dxil') { dxc -dumpbin $path > "$path.txt" }
    }
}
