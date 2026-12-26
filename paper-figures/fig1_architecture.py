"""Fig. 1: components of cadgit."""
from matplotlib.patches import FancyBboxPatch
import style
from style import plt

fig, ax = plt.subplots(figsize=(3.5, 2.25)); ax.set_xlim(0, 100); ax.set_ylim(0, 64); ax.axis("off")


def box(x, y, w, h, title, text, fc="white"):
    ax.add_patch(FancyBboxPatch((x, y), w, h, boxstyle="round,pad=0,rounding_size=1.2", fc=fc, ec="black", lw=0.8))
    ax.text(x + w / 2, y + h - 2.2, title, ha="center", va="top", fontsize=7.2, weight="bold")
    ax.text(x + w / 2, y + h - 6.6, text, ha="center", va="top", fontsize=6.3, linespacing=1.15)


def arrow(x0, y0, x1, y1, s="<|-|>"):
    ax.annotate("", (x1, y1), (x0, y0), arrowprops=dict(arrowstyle=s, lw=0.8, shrinkA=0, shrinkB=0, mutation_scale=7))


box(0, 47, 30, 16, "AutoCAD plugin", "commands, palettes\nC#, .NET 4.8")
box(35, 47, 30, 16, "Command line", "works on DXF files\nC#, .NET 10")
box(70, 47, 30, 16, "Web application", "map, history, review\nReact, OpenLayers")
box(0, 25, 65, 14, "CadGit.Core", "hash, tree, diff, three-way merge, synchronization", "0.94")
box(0, 3, 30, 14, "Local repository", "objects and branches\nnext to the drawing")
box(38, 3, 27, 14, "API server", "Node.js, Express\ncore-ts")
box(74, 3, 26, 14, "Database", "PostgreSQL 16\nPostGIS 3.4")
arrow(15, 47, 15, 39); arrow(50, 47, 50, 39); arrow(15, 25, 15, 17); arrow(51, 25, 51, 17); arrow(65, 10, 74, 10)
ax.plot((85, 85, 60), (47, 21, 21), color="black", lw=0.8); arrow(85, 40, 85, 47, "-|>"); arrow(60, 21, 60, 17, "-|>")
ax.text(49.5, 21, "HTTP(S)", ha="right", va="center", fontsize=6.5); ax.text(86.5, 31, "HTTP(S)", va="center", fontsize=6.5)
style.save("fig1_architecture", tight=False)
