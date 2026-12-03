#!/usr/bin/env python3
"""A speech-like WAV for the editor's CI clips: phrases of syllables with pauses between them, so the Audio lane
draws a real waveform with the shape of a voice. Fixed seed: every run makes the same file.

usage: speech-audio.py <seconds> <out.wav> [seed]
"""
import math
import random
import struct
import sys
import wave

RATE = 22050


def main() -> None:
    seconds = float(sys.argv[1])
    out = sys.argv[2]
    rng = random.Random(int(sys.argv[3]) if len(sys.argv) > 3 else 7)
    total = int(seconds * RATE)
    samples = [0.0] * total
    t = int(0.25 * RATE)
    while t < total:
        # A phrase of 1.2 to 3 s, then a pause.
        phrase_end = min(total, t + int(rng.uniform(1.2, 3.0) * RATE))
        pitch = rng.uniform(110, 190)
        while t < phrase_end:
            length = int(rng.uniform(0.12, 0.28) * RATE)
            loud = rng.uniform(0.25, 0.9)
            for i in range(length):
                if t + i >= total:
                    break
                env = math.sin(math.pi * i / length) ** 2
                s = (t + i) / RATE
                voiced = math.sin(2 * math.pi * pitch * s) + 0.5 * math.sin(4 * math.pi * pitch * s)
                samples[t + i] = loud * env * (0.6 * voiced / 1.5 + 0.4 * rng.uniform(-1, 1))
            t += length + int(rng.uniform(0.02, 0.08) * RATE)
        t += int(rng.uniform(0.3, 0.7) * RATE)
    with wave.open(out, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(b"".join(struct.pack("<h", int(max(-1.0, min(1.0, x)) * 32000)) for x in samples))


if __name__ == "__main__":
    main()
