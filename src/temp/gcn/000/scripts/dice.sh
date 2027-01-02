# dice.sh <seed> <copy> <tick> [ticks of the play, 2500]: who throws dice in that tick of a play in the original, and how often (the play is as long as it was, because the pilot goes by that)
P=$(dirname $(dirname $(readlink -f $0))); O=$P/out/outing/outing; t=$3; n=${4:-2500}; read -r _ cave f s a b c d e < <(head -1 $P/out/batch/$1.txt | tr -d '\0')
$O dice $P/out/$2.iso $cave $f $s $a $b $c $d $e $n 2>/dev/null | grep -a -m1 "dice in tick $t:" | sed 's/.*://' | tr ' ' '\n' | grep x | while read l; do echo "${l#*x} $(addr2line -Cfse $O 0x${l%x*} | tr '\n' ' ')"; done
