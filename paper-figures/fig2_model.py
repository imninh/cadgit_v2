"""Fig. 2: commits share every tree node and object that did not change."""
import style
from style import plt

fig, ax = plt.subplots(figsize=(3.5, 2.2)); ax.set_xlim(0, 100); ax.set_ylim(0, 63); ax.axis("off")


def node(x, y, text, on=False, w=17, h=7):
    ax.add_patch(plt.Rectangle((x - w / 2, y - h / 2), w, h, fc="0.3" if on else "white", ec="black", lw=0.8, zorder=2))
    ax.text(x, y, text, ha="center", va="center", fontsize=6.5, color="white" if on else "black", zorder=3)


def edge(x0, y0, x1, y1, on=False):
    ax.annotate("", (x1, y1 + 3.5), (x0, y0 - 3.5), zorder=1,
                arrowprops=dict(arrowstyle="-|>", lw=0.9 if on else 0.6, color="black" if on else "0.5", shrinkA=0, shrinkB=0, mutation_scale=6))


for y, t in ((58, "commit"), (46, "root tree"), (33, "layer tree"), (20, "bucket"), (6, "object")):
    ax.text(0, y, t, va="center", fontsize=7, style="italic")
node(36, 58, "commit 1"); node(77, 58, "commit 2", True)
ax.annotate("", (44.5, 58), (68.5, 58), arrowprops=dict(arrowstyle="-|>", lw=0.8, shrinkA=0, shrinkB=0, mutation_scale=6)); ax.text(56.5, 59.5, "parent", ha="center", fontsize=6.3)
node(36, 46, "root"); node(77, 46, "root'", True); edge(36, 58, 36, 46); edge(77, 58, 77, 46, True)
node(26, 33, "BUILDING"); node(52, 33, "ROAD"); node(84, 33, "ROAD'", True)
edge(36, 46, 26, 33); edge(36, 46, 52, 33); edge(77, 46, 26, 33); edge(77, 46, 84, 33, True)
node(26, 20, "00 ... ff", w=16); node(47, 20, "00", w=9); node(61, 20, "3f", w=9); node(88, 20, "3f'", True, w=9)
edge(26, 33, 26, 20); edge(52, 33, 47, 20); edge(52, 33, 61, 20); edge(84, 33, 47, 20); edge(84, 33, 88, 20, True)
node(26, 6, "objects", w=16); node(47, 6, "...", w=9); node(60, 6, "$A$", w=9); node(74, 6, "$B$", w=9); node(90, 6, "$B$'", True, w=9)
edge(26, 20, 26, 6); edge(47, 20, 47, 6); edge(61, 20, 60, 6); edge(61, 20, 74, 6); edge(88, 20, 60, 6); edge(88, 20, 90, 6, True)
style.save("fig2_model", tight=False)
