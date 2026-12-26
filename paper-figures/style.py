"""Shared plot style: IEEE single column, 8-point Times New Roman."""
import sys
from pathlib import Path
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

OUT = Path(__file__).parent / "figures"
plt.rcParams.update({
    "font.family": "serif", "font.serif": ["Times New Roman", "Liberation Serif", "DejaVu Serif"],
    "mathtext.fontset": "stix", "font.size": 8, "axes.labelsize": 8, "legend.fontsize": 7,
    "xtick.labelsize": 7.5, "ytick.labelsize": 7.5, "lines.linewidth": 1.2, "lines.markersize": 4,
    "axes.linewidth": 0.6, "axes.grid": True, "axes.axisbelow": True, "grid.linewidth": 0.3, "grid.color": "0.8",
    "figure.figsize": (3.5, 2.45), "legend.framealpha": 0.95, "legend.edgecolor": "0.7",
    "legend.fancybox": False, "pdf.fonttype": 42, "savefig.dpi": 300,
})
BLUE, RED, GREEN, PURPLE, GREY = "#0b4f9e", "#c0392b", "#1b7f4d", "#7a3e9d", "0.35"


def save(name, tight=True):
    OUT.mkdir(exist_ok=True)
    if tight:
        plt.tight_layout(pad=0.4)
    else:
        plt.subplots_adjust(0.005, 0.005, 0.995, 0.995)
    for ext in ("pdf", "png"):
        plt.savefig(OUT / f"{name}.{ext}")
    print("saved", OUT / f"{name}.pdf")
