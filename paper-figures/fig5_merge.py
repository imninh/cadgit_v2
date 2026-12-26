"""Fig. 5: probability that two simultaneous edits need a manual decision (Monte Carlo and eq. (6))."""
import json
import numpy as np
import style
from style import plt, RED, BLUE, GREEN
from drawing import load
from merge import check, merge

print(check(), "merge vectors passed"); rng = np.random.default_rng(1); TRIALS = 1000
_, layers, bodies, layer_of = load(); oids = np.array(sorted(bodies)); keys = sorted(layers)


def first_point(body):
    g = json.loads(body)["geom"]; return (g["vertices"][0] if "vertices" in g else next(g[k] for k in ("position", "center", "start") if k in g))[:2]


xy = np.array([first_point(bodies[o]) for o in oids], float)
near = oids[np.argsort(((xy - np.median(xy, axis=0)) ** 2).sum(1))]


def user(area, m, name):
    """m random edits: 80 % change the content, 10 % move to another layer, 10 % delete."""
    out = {}
    for o, u in zip(rng.choice(area, m, replace=False), rng.random(m)):
        key = layer_of[o]
        if u < .8: out[o] = {"layer": key, "blob": name}
        elif u < .9: out[o] = {"layer": rng.choice([k for k in keys if k != key]), "blob": "base"}
        else: out[o] = None
    return out


def trial(area, m):
    """Number of conflicts. Objects untouched by both users are left out: they cannot conflict."""
    a, b = user(area, m, "a"), user(area, m, "b"); seen = a.keys() | b.keys()
    base = {o: {"layer": layer_of[o], "blob": "base"} for o in seen}
    snap = lambda e: {"layers": {}, "objects": {o: s for o in seen if (s := e.get(o, base[o])) is not None}}
    return len(merge({"layers": {}, "objects": base}, snap(a), snap(b))[1])


PC = .8 ** 2 + 2 * .8 * .1 + 2 * .1 * .1 + .1 ** 2 * (1 - 1 / (len(keys) - 1))   # two edits of one object conflict
print(f"P_c = {PC:.3f}")
ms, line = np.array([1, 3, 10, 30, 100, 300]), np.geomspace(1, 300, 100)
plt.axhline(1, color=RED); plt.text(1.05, 0.94, "Whole file: always", color=RED, fontsize=7, va="top")
for area, label, color, mark in ((near[:500], "Same block (500 objects)", GREEN, "^"), (near[:5000], "Same district (5,000 objects)", BLUE, "o"), (oids, "Whole drawing (50,000 objects)", "black", "s")):
    n = len(area); c = np.array([[trial(area, m) for _ in range(TRIALS)] for m in ms])
    plt.semilogx(line, 1 - (1 - PC * line / n) ** line, color=color); plt.semilogx(ms, (c > 0).mean(1), mark, color=color, mfc="white", label=label)
    for m, r in zip(ms, c):
        print(f"n={n:5d} m={m:3d} P={np.mean(r > 0):.3f} eq={1 - (1 - PC * m / n) ** m:.3f} mean conflicts={r.mean():.2f} eq={PC * m * m / n:.2f}")
plt.xlabel("Objects edited by each user, $m$"); plt.ylabel("Probability of a conflict"); plt.ylim(-0.03, 1.06); plt.xlim(0.95, 320)
plt.legend(loc="center left", bbox_to_anchor=(0, 0.6), fontsize=5.8, handletextpad=0.2, borderpad=0.3); style.save("fig5_merge")
