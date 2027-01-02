# zoo.sh <kind,kind or zoo> <first seed> <count> [more options of batch.py]: fresh plays on the copies with every kind
P=$(dirname $(dirname $(readlink -f $0))); k=$1; a=$2; n=$3; shift 3; V=$(python3 -c "
import sys; print(','.join(f'zoo_{i}.txt' for i in range(10)) if sys.argv[1]=='zoo' else ','.join([f'one_{x}.txt' for x in sys.argv[1].split(',')]+['forest_1.txt','last_2.txt']*('Queen' in sys.argv[1].split(','))+['last_2.txt']*('Houdai' in sys.argv[1].split(','))+['isle_1.txt']*('BlackMan' in sys.argv[1].split(','))+['forest_2.txt']*('SnakeCrow' in sys.argv[1].split(','))+['forest_3.txt']*('KingChappy' in sys.argv[1].split(','))))" $k)
python3 $P/sh/batch.py $a $n -c ${ZOOS:-zoo20,zoo21,zoo22,zoo23} -v $V "$@"
