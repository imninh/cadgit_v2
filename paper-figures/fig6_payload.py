"""Fig. 6: data sent by one push versus number of changed objects."""
import json
import numpy as np
import style
from style import plt, RED, BLUE
from drawing import DATA, Payload

p = Payload(); assert p.root == p.head["root"], "tree encoding differs from cadgit"
print("root hash equals the one written by cadgit:", p.root[:12], " repository objects:", p.n_nodes)
rng = np.random.default_rng(1); ms = np.array([1, 3, 10, 30, 100, 300, 1000, 3000]); MB = 1e6
pushes = [p.push(rng.choice(p.oids, m, replace=False)) for m in ms]
rows = [[r for r in json.load(open(DATA / f)) if r["rate_bps"] == 0] for f in ("measured_push.json", "measured_push_fixed.json")]
for inv, r, color, name in (("full", rows[0], RED, "First version"), ("changed", rows[1], BLUE, "Tree comparison")):
    calc = [p.size(w, inv) / MB for w in pushes]
    plt.loglog(ms, calc, "-", color=color, label=f"{name}, computed"); plt.loglog([q["changed"] for q in r], [q["up_bytes"] / MB for q in r], "s", color=color, mfc="white", label=f"{name}, measured")
    print(name, [f"{m}: {c:.3f} MB" for m, c in zip(ms, calc)])
    for q in r: print(f"   measured m={q['changed']}: {q['up_bytes'] / MB:.2f} MB, computed {calc[list(ms).index(q['changed'])]:.2f} MB")
dwg = json.load(open(DATA / "file_sizes.json"))["dwg"] / MB
plt.axhline(dwg, color="black", lw=0.8, ls=":"); plt.text(1.1, dwg * 1.12, f"Whole DWG file ({dwg:.1f} MB)", fontsize=7)
plt.xlabel("Number of changed objects, $m$"); plt.ylabel("Data sent (MB)"); plt.ylim(0.01, 30); plt.legend(loc="lower right"); style.save("fig6_payload")
