"""Measure real `cadgit push` runs through a rate- and delay-limited TCP proxy.

This script needs the cadgit CLI, a running cadgit server and the 50 000-object
working copy, so it is NOT needed to redraw the figures: its result is stored in
data/measured_push.json and read by fig6_payload.py and fig7_pushtime.py.

usage: python measure_push.py <cadgit.exe> <CADGIT_HOME> <working dir> <drawing.dxf> <server port> <out.json>
"""
import json, os, socket, subprocess, sys, threading, time

CLI, HOME, WORK, DXF, PORT, OUT = sys.argv[1:7]
PORT = int(PORT)
LOW = 0x4000  # BELOW_NORMAL_PRIORITY_CLASS


class Link:
    """Forward TCP; delay each direction by rtt/2 and serialise the uplink at `rate` bit/s."""

    def __init__(self, rate, rtt):
        self.rate, self.delay, self.up, self.down = rate, rtt / 2, 0, 0
        self.free, self.lock = 0.0, threading.Lock()
        self.srv = socket.create_server(("127.0.0.1", 0))
        self.port = self.srv.getsockname()[1]
        threading.Thread(target=self.accept, daemon=True).start()

    def accept(self):
        while True:
            try:
                c, _ = self.srv.accept()
            except OSError:
                return
            c.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
            s = socket.create_connection(("127.0.0.1", PORT))
            s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
            self.pump(c, s, True)
            self.pump(s, c, False)

    def pump(self, a, b, up):
        import queue
        q = queue.Queue(maxsize=4096)

        def rx():
            while True:
                try:
                    d = a.recv(16384)
                except OSError:
                    d = b""
                now = time.perf_counter()
                if up:
                    self.up += len(d)
                    with self.lock:
                        self.free = max(self.free, now) + (len(d) * 8 / self.rate if self.rate else 0)
                        t = self.free
                    # keep at most 50 ms of data queued ahead of the link
                    time.sleep(max(0, t - now - 0.05))
                else:
                    self.down += len(d)
                    t = now
                q.put((t + self.delay, d))
                if not d:
                    return

        def tx():
            while True:
                t, d = q.get()
                w = t - time.perf_counter()
                if w > 0:
                    time.sleep(w)
                try:
                    b.sendall(d) if d else b.shutdown(socket.SHUT_WR)
                except OSError:
                    return
                if not d:
                    return

        threading.Thread(target=rx, daemon=True).start()
        threading.Thread(target=tx, daemon=True).start()


def cli(*args, port=None):
    env = {**os.environ, "CADGIT_HOME": HOME}
    if port:
        env["CADGIT_SERVER"] = f"http://127.0.0.1:{port}"
    p = subprocess.run([CLI, *args], cwd=WORK, env=env, capture_output=True, text=True,
                       encoding="utf-8", errors="replace", creationflags=LOW)
    if p.returncode:
        raise SystemExit(f"{args}: exit {p.returncode}\n{p.stdout[-800:]}\n{p.stderr[-800:]}")
    return p.stdout


def move_vertices(path, m, rem, dx=1.0):
    """Move the first vertex of m objects spread evenly over the drawing."""
    lines = open(path, encoding="utf-8").read().split("\n")
    n = 0; idx = -1; ent = False; section = None; wait = False
    total = 50000
    pick = {(k * total) // m + rem for k in range(m)}
    for i in range(0, len(lines) - 1, 2):
        code, val = lines[i].strip(), lines[i + 1].strip()
        if code == "2" and section == "?":
            section = val
        if code == "0":
            wait = False
            if val == "SECTION":
                section = "?"
            elif val == "ENDSEC":
                section = None
            elif section == "ENTITIES":
                idx += 1; wait = idx in pick
        elif wait and code == "10":
            lines[i + 1] = repr(float(val) + dx); n += 1; wait = False
    open(path, "w", encoding="utf-8", newline="\n").write("\n".join(lines))
    return n


rows = []
cases = [(m, *l) for l in ((0, 0.0), (2e6, 0.05), (2e6, 0.6), (10e6, 0.05)) for m in (10, 100, 1000)]
for i, (m, rate, rtt) in enumerate(cases):
    changed = move_vertices(DXF, m, i % 5)
    cli("commit", "-m", f"ET4250E measurement {i}")
    link = Link(rate, rtt)
    t = time.perf_counter(); out = cli("push", "--json", port=link.port); wall = time.perf_counter() - t
    link.srv.close()
    rows.append(dict(changed=changed, rate_bps=rate, rtt_s=rtt, up_bytes=link.up, down_bytes=link.down,
                     wall_s=round(wall, 3), cli=json.loads(out)))
    print(rows[-1], flush=True)
    json.dump(rows, open(OUT, "w"), indent=1)
