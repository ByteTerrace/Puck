$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$pin = '6eceee0bb121da408050d79a5162bf80756bf925'
if (!(Test-Path out/src)) {
    git clone --no-checkout https://github.com/shokado/shokado.git out/src
    git -C out/src checkout --detach $pin
}
if ((git -C out/src rev-parse HEAD) -ne $pin -or (git -C out/src status --porcelain)) {
    throw "Need a clean out/src at $pin"
}
python3.14 out/src/tools/unified.py out/src/src/lib/shokado out/src/src/lib/bento out/bento.h
