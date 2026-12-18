param([string] $Folder = 'out/opt')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
foreach ($stage in 'vert','frag','comp') {
    $path = "$Folder/shape.$stage.spv"
    spirv-val --target-env vulkan1.3 $path
    $asm = spirv-dis --no-header $path
    if ($asm -match 'OpFunctionCall|OpSRem|OpSMod|OpVariable .* (Function|Private)') {
        throw "$path has calls, signed remainder or local variables"
    }
    $expect = switch ($stage) {
        'vert' { 'BuiltIn VertexIndex','BuiltIn Position','Offset 0$','Offset 8$','PushConstant','OpSelect' }
        'frag' { 'Location 0$','Offset 16$','PushConstant','OriginUpperLeft' }
        'comp' { 'BuiltIn GlobalInvocationId','LocalSize 64 1 1','DescriptorSet 0$','Binding 0$','ArrayStride 4$','StorageBuffer' }
    }
    foreach ($pattern in $expect + @('OpStore','OpEntryPoint .* "main"')) {
        if (!($asm -match $pattern)) { throw "$path missing $pattern" }
    }
    $variant = if ((Split-Path -Leaf $Folder) -eq 'ours') { 'ours' } else { 'opt' }
    $hash = (Get-FileHash $path).Hash
    if ($hash -ne (Get-FileHash "fixtures/$variant/shape.$stage.spv").Hash) { throw "$path differs from fixture" }
    "$path $((Get-Item $path).Length) B, $($asm.Count) instructions $hash"
    $asm | Set-Content "$path.txt"
}
