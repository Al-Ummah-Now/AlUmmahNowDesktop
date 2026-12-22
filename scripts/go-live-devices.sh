#!/usr/bin/env bash
# The go-live trial's devices on a Linux runner: two v4l2loopback cameras fed by ffmpeg, and a microphone and a
# speaker in PulseAudio. The cameras and the tone keep running after this script.
set -euo pipefail
if ! modinfo v4l2loopback >/dev/null 2>&1; then
  sudo apt-get install -y -qq "linux-headers-$(uname -r)" "linux-modules-extra-$(uname -r)" || sudo apt-get install -y -qq "linux-headers-$(uname -r)"
  sudo apt-get install -y -qq v4l2loopback-dkms || { echo "::error::v4l2loopback did not build for $(uname -r)"; cat /var/lib/dkms/v4l2loopback/*/build/make.log 2>/dev/null; exit 1; }
fi
uname -r
modinfo -F version v4l2loopback
sudo modprobe v4l2loopback video_nr=10,11 card_label="Trial camera,Second trial camera" exclusive_caps=1,1
sudo chmod 666 /dev/video10 /dev/video11
work="${RUNNER_TEMP:-/tmp}/trial-camera"
mkdir -p "$work"
cc -O2 -Wall -o "$work/picture" "$(dirname "$0")/../tests/Studio.Trial.Camera/linux.c"
for n in 1 2; do
  nohup bash -c "'$work/picture' $n | ffmpeg -loglevel error -fflags nobuffer -f rawvideo -pix_fmt nv12 -s 1280x720 -r 30 -i - -f v4l2 -pix_fmt yuyv422 /dev/video$((9 + n))" >"$work/camera$n.log" 2>&1 &
done
pulseaudio --check || pulseaudio --start --exit-idle-time=-1
pactl load-module module-null-sink sink_name=trial_speaker sink_properties=device.description=Speaker
pactl load-module module-null-sink sink_name=trial_tone sink_properties=device.description=Tone
pactl load-module module-remap-source master=trial_tone.monitor source_name=trial_microphone source_properties=device.description=Trial_microphone
pactl set-default-sink trial_speaker
pactl set-default-source trial_microphone
nohup ffmpeg -loglevel error -re -f lavfi -i "sine=frequency=440:sample_rate=48000,volume=4" -ac 2 -f pulse -device trial_tone tone >"$work/tone.log" 2>&1 &
sleep 4
cat "$work"/*.log
v4l2-ctl --list-devices
v4l2-ctl -d /dev/video10 --all | head -30
pactl list short sources
