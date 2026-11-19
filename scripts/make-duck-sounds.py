# Makes the duck's alert sounds (docs/features/duck-motion.md §8): self-made 8-bit square waves, no license needed.
# Run from the repository root: python scripts/make-duck-sounds.py src/DesktopAgent/Assets/Sounds
import math, struct, wave, sys, os
RATE = 22050
def tone(freq, ms, duty=0.5, amp=0.32):
    n = int(RATE * ms / 1000); out = []
    for i in range(n):
        t = i / RATE
        phase = (t * freq) % 1.0
        v = 1.0 if phase < duty else -1.0
        env = min(1.0, i / (RATE * 0.004)) * max(0.0, 1.0 - i / n) ** 0.6   # quick attack, soft decay
        out.append(v * amp * env)
    return out
def rest(ms): return [0.0] * int(RATE * ms / 1000)
def save(path, samples):
    with wave.open(path, 'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE)
        w.writeframes(b''.join(struct.pack('<h', int(max(-1, min(1, s)) * 32767)) for s in samples))
out = sys.argv[1]; os.makedirs(out, exist_ok=True)
# timer end: three rising notes C6 E6 G6 (~0.3 s)
save(os.path.join(out, 'timer.wav'), tone(1047, 80, .25) + rest(15) + tone(1319, 80, .25) + rest(15) + tone(1568, 120, .25))
# reminder: two-note ding A5 -> E6 (~0.28 s)
save(os.path.join(out, 'reminder.wav'), tone(880, 110, .5) + rest(20) + tone(1319, 150, .5))
