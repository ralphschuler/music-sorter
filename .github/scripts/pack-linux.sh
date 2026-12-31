#!/usr/bin/env bash
set -euo pipefail
case "$(uname -m):$1" in
  x86_64:linux-x64|aarch64:linux-arm64) ;;
  *) echo "Wrong runner for $1" >&2; exit 1 ;;
esac
archive="artifacts/music-sorter-$1.tar.gz"
test -x artifacts/publish/MusicSorter
cp /usr/share/common-licenses/LGPL-2.1 artifacts/publish/TagLibSharp-LGPL-2.1.txt
cp README.md artifacts/publish/
tar -C artifacts --transform='s,^publish,MusicSorter,' -czf "$archive" publish
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
tar -C "$tmp" -xzf "$archive"
cd "$tmp"
# Exercise the extracted apphost and native rendering libraries on an isolated display.
xvfb-run -a bash -eu <<'TEST'
./MusicSorter/MusicSorter &
pid=$!
trap 'kill "$pid" 2>/dev/null || true' EXIT
for i in {1..60}; do
  kill -0 "$pid"
  window=$(xwininfo -root -tree | awk '/"Music Sorter · Profiles"/ {print $1; exit}')
  if [[ -n "$window" ]] && xwininfo -id "$window" | grep -q "Map State: IsViewable"; then
    exit 0
  fi
  sleep 0.5
done
xwininfo -root -tree
echo 'Music Sorter did not show a window' >&2
exit 1
TEST
