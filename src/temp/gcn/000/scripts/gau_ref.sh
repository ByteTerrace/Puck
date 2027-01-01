# gau_ref.sh: builds the original's screen over the floor (OgawaU's gauges) with src/reference/gauges.cpp, as out/blo/gauges; after blo_ref.sh
P=$(dirname $(dirname $(readlink -f $0))); R=/home/claude/projectpiki/pikmin2; to=$HOME/w/ref; here=$P/src/reference; O=$P/out/blo; bash $P/sh/blo_ref.sh > /dev/null || exit 1; mkdir -p $O/gauge_objects $O/gauge_sources
flags="$(grep '^flags=' $P/sh/blo_ref.sh | sed 's/^flags="//; s/"$//' | sed "s#\$O#$O#g")"
cd $R; U=src/plugProjectOgawaU
for f in $here/gauges.cpp $U/{ogObjCave,ogObjGround,ogCounter,ogCounterRV,ogCounterDay,ogLifeGauge,ogSunMeter,ogPikminCounter,ogDopingScreen,ogOtakaraSensor,ogScaleMgr,ogAngleMgr,ogCatchPiki,ogTotalPokoScreen,ogBloGroup,ogDrawAfter,ogCopyPane,ogScreen,ogSE,ogUtil,DispMemberBase}.cpp \
  src/sysGCU/P2DScreen.cpp src/plugProjectYamashitaU/lifeGaugeMgr.cpp src/plugProjectEbisawaU/{efx2dBase,efx2dEffect}.cpp; do
  # What clang doesn't take is settled in the copies of ~/w/mend.py.
  m=$HOME/w/all/sources/$(basename $f); d=$(dirname $f); [ -f $m ] && f=$m
  # Names of up to eight letters are numbers for the original's compiler alone.
  case $f in $here/*) ;; *) c=$O/gauge_sources/$(basename $f); [ $c -nt $f ] || perl -pe "s/'([^'\\\\\\n]{5,8})'/'0x'.unpack('H*',\$1).'ULL'/ge" $f > $c; f=$c;; esac
  o=$O/gauge_objects/$(basename $f).o; [ $o -nt $f ] && [ $o -nt $here/blo_headers.py ] && [ $o -nt $here/screens.cpp ] && continue
  echo "clang++ $flags -include $here/before.h -I$here -I$d -c $f -o $o"
done | xargs -P 3 -d '\n' -I{} sh -c '{} || exit 255' || exit 1
L="$(ls $O/gauge_objects/*.o) $(ls $O/objects/*.o | grep -v screens.cpp.o) $(ls $HOME/w/all/objects/*.o | grep 'sysGCU__graphics\|JSystem__JMath\|__node.cpp') $(ls $to/objects/*.c.o)"
ld.lld -m elf_i386 -static -z muldefs --gc-sections -e _start --noinhibit-exec --error-limit=0 --no-demangle --warn-unresolved-symbols -o $O/first $L 2>&1 | grep -o "undefined symbol: .*" | sed 's/undefined symbol: //' | sort -u > $O/gauge_undefined.txt
(echo .text; while read n; do echo ".globl $n"; echo "$n:"; done < $O/gauge_undefined.txt; echo " xor %eax, %eax"; echo " ret") > $O/gauge_stubs.s; clang --target=i386-unknown-openbsd -c $O/gauge_stubs.s -o $O/gauge_stubs.obj
ld.lld -m elf_i386 -static -z muldefs --gc-sections -e _start --error-limit=20 -o $O/gauges $L $O/gauge_stubs.obj; c++filt < $O/gauge_undefined.txt | grep -v "^GX\|^DC\|^OS" | tr '\n' ';'; echo
