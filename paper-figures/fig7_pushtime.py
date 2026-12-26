"""Fig. 7: measured time of real cadgit pushes before and after the tree comparison."""
import json
import numpy as np
import style
from style import plt, RED, BLUE
from drawing import DATA

w, top = 0.38, 0
for name, file, color, shift in (("First version", "measured_push.json", RED, -0.5), ("Tree comparison", "measured_push_fixed.json", BLUE, 0.5)):
    rows = [r for r in json.load(open(DATA / file)) if r["rate_bps"] in (0, 2e6) and r["rtt_s"] in (0, .05)]
    x = np.arange(len(rows)); y = [r["wall_s"] for r in rows]; top = max(top, *y)
    for i, v in zip(x, y): plt.text(i + shift * w, v + 0.6, f"{v:.1f}", ha="center", fontsize=6.3)
    plt.bar(x + shift * w, y, w, color=color, ec="black", lw=0.4, label=name); print(name, [(r["changed"], r["rate_bps"], v) for r, v in zip(rows, y)])
plt.xticks(x, [r["changed"] for r in rows]); plt.grid(axis="x", visible=False); plt.axvline(2.5, color="0.6", lw=0.6)
plt.ylim(0, top * 1.38); plt.text(1, top * 1.02, "Same computer", ha="center", fontsize=7); plt.text(3.35, top * 1.02, "2 Mbit/s, 50 ms", ha="center", fontsize=7)
plt.xlabel("Number of changed objects, $m$"); plt.ylabel("Time of one push (s)"); plt.legend(loc="upper center", ncols=2); style.save("fig7_pushtime")
