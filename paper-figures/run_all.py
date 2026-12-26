"""Draw every figure of the paper: python run_all.py"""
import subprocess, sys, time
from pathlib import Path
here = Path(__file__).parent
for f in sorted(here.glob("fig*.py")):
    t = time.time(); print("==", f.name, flush=True)
    subprocess.run([sys.executable, str(f)], cwd=here, check=True); print(f"   {time.time() - t:.1f} s")
