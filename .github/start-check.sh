#!/bin/bash
# usage: start-check.sh <upeko program>
# Starts the program that a release ships. Trimming can break it in a way that no build step shows.
program=$1
logs=~/Documents/upeko/logs

run=
if [ "$RUNNER_OS" = Linux ]; then
  sudo apt-get update -qq && sudo apt-get install -y -qq xvfb > /dev/null
  run="xvfb-run -a"
fi

mkdir -p ~/Documents
chmod +x "$program"
$run "$program" > output.txt 2>&1 &
pid=$!

# Upeko logs its update check one second after the window opens.
started=
for _ in $(seq 60); do
  sleep 1
  if grep -qsE "Upeko (is up to date|update available)|Error checking for Upeko" "$logs"/*.log; then
    started=yes
    sleep 5
    break
  fi
done

cat output.txt "$logs"/*.log
if [ -z "$started" ] || grep -q "\[FTL\]" "$logs"/*.log || ! kill -0 "$pid"; then
  echo "::error::Upeko did not start, or it stopped."
  exit 1
fi

kill "$pid"
