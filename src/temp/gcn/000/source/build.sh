# build.sh <checkout of pikmin2> <folder>: the original's files that the port has so far, for a PC, with reference.cpp
set -e
from=$(realpath "$1"); mkdir -p "$2/objects"; to=$(realpath "$2"); here=$(cd "$(dirname "$0")" && pwd)
[ "$to/made" -nt "$here/headers.py" ] || { python3 -I "$here/headers.py" "$from" "$to/include" && touch "$to/made"; }
N=src/plugProjectNishimuraU M=src/Dolphin/MSL_C/MSL_Common_Embedded/Math/Double_precision
files="$here/reference.cpp $here/runtime.cpp $to/sources/JMATrigonometric.cpp $to/sources/sysMath.cpp src/sysCommonU/node.cpp
$(find $from/src/Dolphin/MSL_C -name rand.c)
$M/k_sin.c $M/k_cos.c $M/s_sin.c $M/s_cos.c $M/s_atan.c $M/e_asin.c $to/sources/w_asin.c $M/e_rem_pio2.c $M/k_rem_pio2.c $M/s_floor.c $M/s_ceil.c $M/e_log10.c $to/sources/w_log10.c $M/e_log.c $M/s_copysign.c $M/s_ldexp.c
$N/MapUnit.cpp $N/MapNode.cpp $N/EnemyUnit.cpp $N/RandMapMgr.cpp $N/RandMapDraw.cpp $N/RandMapChecker.cpp $N/RandMapUnit.cpp $N/RandEnemyUnit.cpp
$N/DoorNode.cpp $N/MapUnitGenerator.cpp $N/RandMapScore.cpp $N/ItemUnit.cpp $N/RandItemUnit.cpp $N/GateUnit.cpp $N/RandGateUnit.cpp
$N/RandPlantUnit.cpp $N/RandCapEnemyUnit.cpp $N/ObjectLayout.cpp src/plugProjectKandoU/gameCaveInfo.cpp src/plugProjectKandoU/gameMapParts.cpp
src/sysCommonU/tagparams.cpp src/sysCommonU/parameters.cpp src/sysCommonU/id32.cpp src/sysCommonU/stream.cpp
src/plugProjectYamashitaU/enemyInfo.cpp src/plugProjectKandoU/pathfinder.cpp src/plugProjectKandoU/routeMgr.cpp src/plugProjectKandoU/gameCPlate.cpp
src/sysGCU/matMath.cpp $to/sources/creature.cpp $to/sources/cellPyramid.cpp src/plugProjectKandoU/updateMgr.cpp src/plugProjectKandoU/cellIterator.cpp
src/plugProjectKandoU/sweepPrune.cpp src/sysCommonU/geometry.cpp src/sysCommonU/mapCollision.cpp src/sysCommonU/geomIntersection.cpp
src/plugProjectKandoU/fakePiki.cpp src/plugProjectKandoU/piki.cpp $to/sources/navi.cpp src/plugProjectKandoU/aiFormation.cpp
src/plugProjectKandoU/gameFootmark.cpp src/plugProjectKandoU/gameStat.cpp $to/sources/collinfo.cpp src/plugProjectKandoU/creatureStick.cpp
src/sysCommonU/mapCode.cpp src/plugProjectKandoU/aiTransport.cpp $to/sources/aiPrimitives.cpp $to/sources/pelletMgr.cpp
$to/sources/enemyBase.cpp src/plugProjectYamashitaU/enemyFSM.cpp src/plugProjectYamashitaU/enemyAction.cpp
src/plugProjectYamashitaU/enemyAnimatorBase.cpp src/plugProjectYamashitaU/KochappyBase.cpp $to/sources/kochappyState.cpp
src/plugProjectYamashitaU/kochappyAnimator.cpp src/plugProjectKandoU/pelletCarry.cpp $to/sources/pikiMgr.cpp src/plugProjectKandoU/dynCreature.cpp src/plugProjectKandoU/gameDynamics.cpp
src/JSystem/J3D/J3DMaterialFactory.cpp src/JSystem/J3D/J3DTevs.cpp src/JSystem/J3D/J3DTransform.cpp src/JSystem/J3D/J3DJoint.cpp src/JSystem/J3D/J3DJointFactory.cpp"
# OpenBSD, since there a size is an unsigned long, as the original has it, and all is ELF without a system's own start.
# The Microsoft ways are those of the original's compiler: a template finds the names of its base.
flags="--target=i386-unknown-openbsd -march=haswell -mfpmath=sse ${LEVEL:--O2} -w -fno-rtti -fno-exceptions -fno-builtin -fno-stack-protector
 -fno-pie -fno-strict-aliasing -fno-delete-null-pointer-checks -fno-threadsafe-statics -fwrapv -ffp-contract=on -ffunction-sections -fms-compatibility
 -nostdinc -nostdinc++ -I$to/include -I$to/include/stl -DVERSION_GPVE01"
flags=$(echo $flags)
cd "$from"
for f in $files; do
  o=$to/objects/$(basename "$f").o
  [ "$o" -nt "$f" ] && [ "$f" != "$here/reference.cpp" ] && [ "$f" != "$here/runtime.cpp" ] && [ -z "$ALL" ] && continue
  case $f in
    *runtime.cpp) echo "${CXX:-clang++} $flags -std=gnu++17 -I$here -c $f -o $o";;
    *.c) echo "${CC:-clang} $flags -D_IEEE_LIBM -Wno-implicit-function-declaration -include math.h -c $f -o $o";;
    *) echo "${CXX:-clang++} $flags -std=gnu++17 -Wno-register -fdelayed-template-parsing -include $here/before.h -I$here -c $f -o $o";;
  esac
done | xargs -P "$(nproc)" -d '\n' -I{} sh -c '{} || exit 255'
# What no question reaches (drawing, reading files) stays unanswered, and is told in missing.txt.
ld.lld -m elf_i386 -static -z muldefs --gc-sections -e _start --unresolved-symbols=ignore-all -o "$to/reference" "$to/objects/reference.cpp.o" "$to/objects/runtime.cpp.o" $(ls "$to"/objects/*.o | grep -v "/reference.cpp.o\|/runtime.cpp.o")
ld.lld -m elf_i386 -static -z muldefs --gc-sections -e _start --warn-unresolved-symbols -o /dev/null "$to/objects/reference.cpp.o" "$to/objects/runtime.cpp.o" $(ls "$to"/objects/*.o | grep -v "/reference.cpp.o\|/runtime.cpp.o") 2>&1 | grep 'undefined symbol' | sort -u > "$to/missing.txt" || true
