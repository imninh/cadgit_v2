"""Fig. 8: measured time of cadgit operations on a drawing of 50 000 objects."""
import json
import numpy as np
import style
from style import plt, BLUE
from drawing import DATA

rows = json.load(open(DATA / "operations.json")); once = {"Import DXF", "First commit", "First push", "Clone"}
y = np.arange(len(rows))[::-1]; t = [r["seconds"] for r in rows]
plt.figure(figsize=(3.5, 2.7))
plt.barh(y, t, 0.66, color=["0.65" if r["operation"] in once else BLUE for r in rows], ec="black", lw=0.4)
for i, v in zip(y, t): plt.text(v + 0.5, i, f"{v:.1f}", va="center", fontsize=6.8)
plt.yticks(y, [r["operation"] for r in rows]); plt.xlim(0, 40); plt.xlabel("Time (s)"); plt.grid(axis="y", visible=False)
plt.legend([plt.Rectangle((0, 0), 1, 1, fc=c, ec="black", lw=0.4) for c in ("0.65", BLUE)], ["Once per drawing", "Daily work"], loc="lower right")
style.save("fig8_operations"); print("largest peak memory:", max(r["peak_mb"] for r in rows), "MB")
