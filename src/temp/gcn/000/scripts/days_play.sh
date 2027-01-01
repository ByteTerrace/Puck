# days_play.sh <first seed> <count> [-t ticks] [-j workers]: fresh plays of the ground levels of the four made-up copies, recorded by the original and played by the port
P=$(dirname $(dirname $(readlink -f $0))); a=$1; n=$2; shift 2
python3 $P/sh/batch.py $a $n -c days30,days31,days32,days33 -v ${V:-course_0,course_1,course_2_3,course_3_1,course_0_31} -f 1 -j 2 "$@"
