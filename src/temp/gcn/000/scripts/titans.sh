# titans.sh <first seed> <count> [more options of batch.py]: plays on the copies where the Titan is alone and the Pikmin are strong
P=$(dirname $(dirname $(readlink -f $0))); a=$1; n=$2; shift 2; ZOOS=titan20,titan21,titan22,titan23 bash $P/sh/zoo.sh BigTreasure $a $n "$@"
