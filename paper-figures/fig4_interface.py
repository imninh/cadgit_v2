"""Fig. 4: screenshots of the running system (data/screens), cropped and placed side by side."""
import style
from style import plt
from drawing import DATA

shots = [("acad-conflict.png", (0, 525, 720, 1085), "(a) Conflict palette in AutoCAD"),
         ("web-commit.png", (390, 345, 1340, 935), "(b) Changes of one commit"),
         ("web-big-raster.png", (110, 290, 1010, 890), "(c) Drawing with 50,000 objects")]
fig, axes = plt.subplots(1, 3, figsize=(7.16, 1.88), gridspec_kw=dict(width_ratios=[(b[2] - b[0]) / (b[3] - b[1]) for _, b, _ in shots]))
for ax, (name, (x0, y0, x1, y1), title) in zip(axes, shots):
    ax.imshow(plt.imread(DATA / "screens" / name)[y0:y1, x0:x1], interpolation="lanczos"); ax.set_xticks([]); ax.set_yticks([]); ax.grid(False); ax.set_xlabel(title, fontsize=8, labelpad=3)
fig.subplots_adjust(0.004, 0.13, 0.996, 0.995, wspace=0.03); style.OUT.mkdir(exist_ok=True)
for ext in ("pdf", "png"):
    plt.savefig(style.OUT / f"fig4_interface.{ext}")
