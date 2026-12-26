"""Fig. 3: real changes of the HUST campus area between two versions (OpenStreetMap, 2020 and 2023)."""
import json
import numpy as np
from matplotlib.lines import Line2D
import style
from style import plt, RED, GREEN
from drawing import DATA

ORANGE = "#c65300"


def load(year):
    ways = json.load(open(DATA / f"hust-{year}.json", encoding="utf-8"))["elements"]
    return {w["id"]: tuple((g["lon"], g["lat"]) for g in w["geometry"]) for w in ways}


old, new = load(2020), load(2023); both = old.keys() & new.keys()
groups = [("Unchanged", "0.6", [new[i] for i in both if old[i] == new[i]]),
          ("Modified", ORANGE, [new[i] for i in both if old[i] != new[i]]),
          ("Added", GREEN, [new[i] for i in new.keys() - old.keys()]),
          ("Deleted", RED, [old[i] for i in old.keys() - new.keys()])]
lon0, lat0 = 105.846, 21.005; k = 111.32 * np.cos(np.radians(lat0))
fig, ax = plt.subplots(figsize=(3.5, 2.75))
for name, color, ways in groups:
    for w in ways:
        p = np.array(w); ax.plot((p[:, 0] - lon0) * k, (p[:, 1] - lat0) * 110.7, color=color, lw=0.6, ls="--" if name == "Deleted" else "-")
ax.set_aspect("equal"); ax.set_xlim(-0.95, 0.95); ax.set_ylim(-0.72, 0.72); ax.grid(False)
ax.set_xlabel("East (km)"); ax.set_ylabel("North (km)")
fig.legend([Line2D([], [], color=c, ls="--" if n == "Deleted" else "-") for n, c, _ in groups], [f"{n} ({len(w)})" for n, _, w in groups],
           loc="upper center", ncols=4, fontsize=6.3, handlelength=1.3, columnspacing=0.9, handletextpad=0.4, frameon=False)
plt.tight_layout(pad=0.4, rect=(0, 0, 1, 0.94))
for ext in ("pdf", "png"):
    style.OUT.mkdir(exist_ok=True); plt.savefig(style.OUT / f"fig3_history.{ext}")
print("2020:", len(old), "objects, 2023:", len(new), "objects;", {n: len(w) for n, _, w in groups}, "total changes", sum(len(w) for n, _, w in groups[1:]))
