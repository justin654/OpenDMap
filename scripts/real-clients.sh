#!/bin/sh
# Runs the real-client tests on game folders, two at a time or as many as -j says:
#   sh scripts/real-clients.sh [-j <number>] <folder> [<folder> ...]
at_once=2
if [ "$1" = -j ]; then at_once=$2; shift 2; fi
if [ $# = 0 ] || ! [ "$at_once" -ge 1 ]; then echo "usage: sh $0 [-j <number>] <folder> [<folder> ...]"; exit 2; fi
cd "$(dirname "$0")/.." || exit 1
dotnet build tests/OpenDMap.Tests -v q -nologo | grep -E "error" && exit 1
out=artifacts/real-clients; mkdir -p $out; rm -f $out/*.txt
timed="*.Real_maps_are_timed" # it measures time, so it comes after the others

# run <answers> <folder> <which tests>
run() {
  answers=$1; echo "==== $2" > "$answers"; export OPENDMAP_CLIENTS="$2"; shift 2
  tests/OpenDMap.Tests/bin/Debug/net10.0/OpenDMap.Tests "$@" -showliveoutput -nocolor >> "$answers" 2>&1
  echo "exit $?" >> "$answers"
}

n=0
for folder in "$@"; do
  n=$((n+1))
  run $out/$n.txt "$folder" -method "OpenDMap.Tests.RealClientTests.*" -method "*.Real_*" -method- "$timed" &
  [ $((n % at_once)) != 0 ] || wait
done
wait
n=0
for folder in "$@"; do
  n=$((n+1))
  run $out/$n-times.txt "$folder" -method "$timed" &
  [ $((n % at_once)) != 0 ] || wait
done
wait
grep -hvE "^ *$|xUnit.net|Discover|Starting" $out/*.txt
! grep -LE "^exit 0" $out/*.txt | grep -q .
