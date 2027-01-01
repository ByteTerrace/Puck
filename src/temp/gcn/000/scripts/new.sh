# new.sh <name>: another workplace beside this one, ~/w/ws/<name>, with a branch of its own, ready to run
P=$(dirname $(dirname $(readlink -f $0))); W=~/w/ws/$1; mkdir -p ~/w/ws; git -C $P worktree add -q -b $1 $W || exit 1; mkdir -p $W/out; cp -r $P/out/outing $W/out/; cp $P/out/*.iso $W/out/; echo $W
