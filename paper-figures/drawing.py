"""Object-level representation of the 50 000-object test drawing (same encoding as cadgit).

data/drawing.jsonl.gz holds the 50 000 real map objects used in the paper:
one JSON line per layer and one line [object id, canonical body] per object.
"""
import gzip, hashlib, json
from pathlib import Path
import numpy as np

DATA = Path(__file__).parent / "data"
HTTP_HEADERS = 230        # bytes of request line and headers per HTTP request (approximate)
HASH_ENTRY = 67           # bytes of one quoted hash and its comma in the inventory request
INVENTORY_LIMIT = 10_000  # hashes per inventory request (protocol limit)


def dumps(o):
    """Canonical JSON: sorted keys, no spaces, UTF-8."""
    return json.dumps(o, sort_keys=True, separators=(",", ":"), ensure_ascii=False)


def digest(kind, body):
    return hashlib.sha256(f"cadgit/{kind}/v1\n{body}".encode()).hexdigest()


def load():
    """Return (header, layers {key: line}, objects {oid: body}, layer_of {oid: key})."""
    layers, objects, layer_of, head, key = {}, {}, {}, None, None
    with gzip.open(DATA / "drawing.jsonl.gz", "rt", encoding="utf-8") as f:
        for line in f:
            v = json.loads(line)
            if isinstance(v, list):
                objects[v[0]] = v[1]; layer_of[v[0]] = key
            elif "root" in v:
                head = v
            else:
                key = v["layer"]; layers[key] = v
    return head, layers, objects, layer_of


def build_tree(layers, blob_of, layer_of, digits=2):
    """Bucket -> layer -> root Merkle tree. Return (root hash, {hash: body})."""
    group = {k: {} for k in layers}
    for oid in sorted(blob_of):
        group[layer_of[oid]].setdefault(oid[:digits], []).append([oid, blob_of[oid]])
    trees, entries = {}, []
    for key in sorted(layers):
        buckets = []
        for b in sorted(group[key]):
            body = dumps({"objects": group[key][b], "t": "bucket", "v": 1})
            h = digest("tree", body); trees[h] = body; buckets.append([b, h])
        body = dumps({"buckets": buckets, "name": layers[key]["name"], "props": layers[key]["props"],
                      "t": "layer", "v": 1})
        h = digest("tree", body); trees[h] = body; entries.append([key, h])
    body = dumps({"layers": entries, "t": "root", "v": 1})
    root = digest("tree", body); trees[root] = body
    return root, trees


def wire_object(kind, body):
    """One object exactly as it is written in the upload request."""
    return json.dumps({"hash": digest(kind, body), "kind": kind, "body": body},
                      separators=(",", ":"), ensure_ascii=False)


def edit(body):
    """Move the first vertex (or the position) of an object by one metre."""
    v = json.loads(body); g = v["geom"]
    for k in ("vertices", "position", "center", "start"):
        if k in g:
            p = g[k][0] if k == "vertices" else g[k]
            p[0] += 1_000_000
            return dumps(v)
    raise ValueError(v["type"])


class Payload:
    """Exact upload size of a push that changes a given set of objects."""

    def __init__(self):
        self.head, self.layers, self.objects, self.layer_of = load()
        self.oids = sorted(self.objects)
        self.blob = {o: digest("blob", b) for o, b in self.objects.items()}
        self.root, self.trees = build_tree(self.layers, self.blob, self.layer_of)

    def push(self, changed):
        """Return the list of wire objects that the server does not have yet."""
        blob, out = dict(self.blob), []
        for o in changed:
            b = edit(self.objects[o]); blob[o] = digest("blob", b); out.append(wire_object("blob", b))
        root, trees = build_tree(self.layers, blob, self.layer_of)
        out += [wire_object("tree", b) for h, b in trees.items() if h not in self.trees]
        commit = dumps({"author": {"id": "1", "name": "user"}, "message": "update",
                        "parents": ["0" * 64], "t": "commit", "time": "2026-12-24T00:00:00Z",
                        "tree": root, "v": 1})
        out.append(wire_object("commit", commit))
        return out

    def size(self, wire, inventory="changed", compress=False):
        """Bytes sent by the client: inventory of hashes + objects + HTTP headers.

        inventory="full" is the original client: it asks the server about every
        node of the new version. "changed" asks only about nodes that differ
        from the parent version.
        """
        body = ('{"objects":[' + ",".join(wire) + "]}").encode()
        n = len(gzip.compress(body, 6, mtime=0)) if compress else len(body)
        hashes = self.n_nodes if inventory == "full" else len(wire)
        return n + HASH_ENTRY * hashes + requests(hashes) * HTTP_HEADERS

    @property
    def n_nodes(self):
        return len(set(self.blob.values())) + len(self.trees) + 1


def requests(hashes):
    """HTTP requests of one push: refs, 2 commit look-ups, inventory, objects, ref update."""
    return 5 + int(np.ceil(hashes / INVENTORY_LIMIT))
