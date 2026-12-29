#!/bin/bash
# touch.sh <program of the rivals>: list_sum 16KiB as it is, and after one byte of the page behind the list was written by gdb
for t in 'echo' 'set *(char*)(*(long*)($rdi+16)+16384)=0'; do
  taskset -c 4 gdb -q -batch -ex "set pagination off" -ex "break run_sum" -ex run -ex "$t" -ex "delete" -ex continue --args $1 --only list_sum 2>&1 | grep "16KiB"
done
