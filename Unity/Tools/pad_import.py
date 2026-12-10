# Converts a launch pad survey of KSPTestHarness (action "survey": height.csv on a 1 m grid and survey.txt with KSP's
# flame-trench smoke emitters) into a pad file for the preview and the viewer:
#   Assets/PlumeFX/Preview/Resources/PlumeFXPads/<name>.bytes
#
# usage: python pad_import.py <survey folder> <name> [half-size in m, default 100]
#
# Frame as in the survey: x east, z north, y up, the rocket above (0, 0). Heights are stored relative to the terrain
# around the pad (median of the ring 60-100 m from the rocket), so the terrain is at 0 like the preview's ground plane.
#
# File layout (little endian):
#   char[8] "PFXPAD01"
#   int32 half, float32 step                 grid: (2 half + 1)^2 points, x and z from -half*step to +half*step
#   float32 deck                             height of the deck under the rocket above the terrain
#   int32 n, then n x (float32 x, y, z)      KSP's trench smoke emitters near the pad (raw, as the plugin gets them)
#   int16[(2 half + 1)^2] height in cm       rows from south (z = -half) to north, x from west to east
#   uint8[(2 half + 1)^2] surface            0 = grass, 1 = concrete (pad structures)
import sys, os, re, csv, struct
import numpy as np

src, name = sys.argv[1], sys.argv[2]
half = int(sys.argv[3]) if len(sys.argv) > 3 else 100

rows = list(csv.reader(open(os.path.join(src, "height.csv"))))
xs = np.array([float(v) for v in rows[0][1:]])
zs = np.array([float(r[0]) for r in rows[1:]])
H = np.array([[float(v) if v != "" else np.nan for v in r[1:]] for r in rows[1:]])
step = xs[1] - xs[0]
# rows of the csv run from north to south: flip to south -> north
if zs[0] > zs[-1]:
    zs = zs[::-1]
    H = H[::-1, :]
ix = np.where(np.abs(xs) <= half * step + 1e-3)[0]
iz = np.where(np.abs(zs) <= half * step + 1e-3)[0]
H = H[np.ix_(iz, ix)]
X, Z = np.meshgrid(xs[ix], zs[iz])
R = np.hypot(X, Z)
ring = H[(R >= 60) & (R <= 100) & ~np.isnan(H)]
terrain = float(np.median(ring))
H = H - terrain
H[np.isnan(H)] = 0.0
deck = float(H[half, half])

# surface: raised structures are concrete; a pad at ground level (KSC level 1) is a concrete disc of ~20 m
surface = (H > 0.3).astype(np.uint8)
if deck < 0.5:
    surface[R <= 20.0] = 1
# terrain cells fade to 0 towards the edge of the patch (no step against the preview's ground plane)
fade = np.clip((half * step - np.maximum(np.abs(X), np.abs(Z))) / 15.0, 0.0, 1.0)
H = np.where(surface == 0, H * fade, H)

emit = []
for line in open(os.path.join(src, "survey.txt")):
    m = re.search(r"(ps\[\]|child) (.+?) at \(([-\d.]+) ([-\d.]+) ([-\d.]+)\)", line)
    if m:
        x, y, z = float(m.group(3)), float(m.group(4)), float(m.group(5))
        if abs(x) < 300 and abs(z) < 300:
            emit.append((x, y - terrain, z))

out_dir = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Assets", "PlumeFX", "Preview", "Resources", "PlumeFXPads")
os.makedirs(out_dir, exist_ok=True)
out = os.path.join(out_dir, name + ".bytes")
with open(out, "wb") as f:
    f.write(b"PFXPAD01")
    f.write(struct.pack("<iff", half, step, deck))
    f.write(struct.pack("<i", len(emit)))
    for e in emit:
        f.write(struct.pack("<fff", *e))
    f.write(np.round(H * 100).clip(-32767, 32767).astype("<i2").tobytes())
    f.write(surface.astype(np.uint8).tobytes())
print("%s: %dx%d, step %.1f m, terrain %.2f m (survey frame), deck %.2f m above it, %d emitters, max height %.1f m"
      % (out, H.shape[1], H.shape[0], step, terrain, deck, len(emit), H.max()))
