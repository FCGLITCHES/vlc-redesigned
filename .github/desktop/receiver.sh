#!/usr/bin/env bash
# Films with Dolby and DTS sound on an output that takes them undecoded, as a TV or receiver does. At normal speed they go
# there as they are. At any other speed the player has to decode them, or nothing is heard.
#   receiver.sh APP_FOLDER OUT_FOLDER
set -eu
here=$(cd "$(dirname "$0")" && pwd); work=$(mktemp -d)
for f in ac3 eac3 dca; do
  ffmpeg -v error -f lavfi -i testsrc2=s=640x360:r=25:d=40 -f lavfi -i sine=440:r=48000:d=40 -af "pan=5.1(side)|c0=c0|c1=c0|c2=c0|c4=c0|c5=c0" \
    -c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a $f -strict -2 "$work/$f.mkv" &
done; wait
cat > "$work/script.txt" <<X
open $work/ac3.mkv
waitplaying 20000
wait 2000
mark ac3-at-1x
wait 2000
mark change
rate 1.5
wait 1500
mark ac3-at-1.5x
wait 2000
mark change
rate 0.5
wait 2500
mark ac3-at-0.5x
wait 2000
mark change
rate 1.5
open $work/dca.mkv
waitplaying 20000
wait 2500
mark dts-opened-at-1.5x
wait 2000
mark change
wait 800
rate 1
open $work/eac3.mkv
waitplaying 20000
wait 2000
mark eac3-at-1x
wait 2000
mark change
rate 2
wait 1500
mark eac3-at-2x
wait 2000
mark change
quit
X
export XDG_RUNTIME_DIR=$work; unset PULSE_SERVER
pulseaudio --exit-idle-time=-1 -n -L 'module-null-sink sink_name=tv rate=48000 formats="pcm; ac3-iec61937; eac3-iec61937; dts-iec61937"' -L module-native-protocol-unix >"$work/server.txt" 2>&1 & server=$!
for _ in $(seq 20); do pactl info >/dev/null 2>&1 && break; sleep 0.25; done
pactl list sinks | grep -q ac3-iec61937 || { echo "the test output doesn't take AC3"; cat "$work/server.txt"; exit 1; }
# What the output is given (undecoded or not) and how loud it is, at each mark of the script.
python3 - "$2/trace.log" "$work/stop" > "$work/heard.txt" <<'P' &
import array, math, os, re, statistics, subprocess, sys, threading, time
level, seen, parec = [], {}, None
def listen(p):
    while d := p.stdout.read(19200):
        s = array.array("h", d); level.append((time.time(), math.sqrt(sum(x * x for x in s) / len(s)) / 32768))
# Only decoded sound is listened to: a listener holds the output at its rate, and E-AC3 undecoded needs four times that.
def ears(on):
    global parec
    if on and not parec:
        parec = subprocess.Popen(["parec", "-d", "tv.monitor", "--format=s16le", "--rate=48000", "--channels=2", "--latency-msec=50"], stdout=subprocess.PIPE)
        threading.Thread(target=listen, args=(parec,), daemon=True).start()
    elif parec and not on: parec.kill(); parec.wait(); parec = None
while not os.path.exists(sys.argv[2]):
    time.sleep(0.2)
    try: mark = re.findall(r"\bmark (\S+)", open(sys.argv[1], errors="replace").read())[-1]
    except (OSError, IndexError): continue
    form = re.findall(r"Format: ([\w-]+)", subprocess.run(["pactl", "list", "sink-inputs"], capture_output=True, text=True).stdout)
    ears(mark != "change" and form[:1] == ["pcm"])
    loud = [l for t, l in level[-20:] if t > time.time() - 0.25]
    if mark != "change": seen.setdefault(mark, []).append((form[0] if form else "nothing", max(loud, default=0)))
ears(False)
for mark, all in seen.items():
    print(mark, statistics.mode(f for f, _ in all), f"{statistics.median(l for _, l in all):.3f}", flush=True)
P
ears=$!; code=0
REAL=1 bash "$here/run.sh" "$1" "$work/script.txt" "$2" || code=$?
touch "$work/stop"; wait $ears; kill $server
cp "$work/heard.txt" "$2/"; echo "== what the receiver got"; cat "$work/heard.txt"
[ $code = 0 ] || exit $code
# These two prove that this output really gets undecoded sound: otherwise the rest would say nothing.
for want in "ac3-at-1x ac3-iec61937" "eac3-at-1x eac3-iec61937"; do grep -q "^$want " "$work/heard.txt" || { echo "not as expected: $want"; exit 1; }; done
for at in ac3-at-1.5x ac3-at-0.5x dts-opened-at-1.5x eac3-at-2x; do
  awk -v at=$at '$1 == at && $2 == "pcm" && $3 > 0.03 { ok = 1 } END { exit !ok }' "$work/heard.txt" || { echo "silent: $at"; bad=1; }
done
[ -z "${bad:-}" ]
