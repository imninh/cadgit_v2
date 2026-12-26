"""Chuyen mot tep OSM (.osm.pbf hoac .osm) thanh DXF R2007 cho cadgit.

KHONG goi mang, chi doc tep nguon. Cat theo ranh gioi hanh chinh `admin_level=4`
ten "Hà Nội"; khong dung duoc da giac thi phai truyen `--bbox`.

Cach chieu, goc toa do, XData `CADGIT` va `oid` tat dinh giong `build_dxf.py`:
UTM 48N (EPSG:32648) tru (580000, 2320000), don vi met. Toa do am la binh
thuong voi phan Ha Noi nam phia tay hoac nam cua goc.

Doi tuong giao voi ranh gioi duoc giu NGUYEN ven (khong cat hinh tai bien).
Rieng `ADMIN_BOUNDARY` chi giu vong co it nhat nua dien tich nam trong ranh
gioi, de khong keo theo tinh lang gieng hay vung lon bao trum Ha Noi.

Ghi DXF theo kieu dong (streaming): ezdxf tao khung (header, bang layer,
OBJECTS), entity duoc ghi thang ra tep nen bo nho khong tang theo so object.
"""

import argparse
import hashlib
import heapq
import io
import os
import re
import sys
import tempfile
import time

# `python -I` khong tu them thu muc cua script vao sys.path.
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from build_dxf import APPID, ORIGIN_EASTING, ORIGIN_NORTHING, oid_for_way  # noqa: E402

HANOI_NAMES = ("Thành phố Hà Nội", "Hà Nội")

MAJOR_HIGHWAYS = frozenset(
    f"{base}{suffix}"
    for base in ("motorway", "trunk", "primary", "secondary", "tertiary")
    for suffix in ("", "_link")
)
FILTER_KEYS = ("name", "highway", "railway", "waterway", "building", "natural",
               "landuse", "water", "boundary")
LAYER_COLORS = {
    "BUILDING": 8, "ROAD_MAJOR": 1, "ROAD_MINOR": 7, "RAILWAY": 6, "WATER": 5,
    "WATERWAY": 4, "ADMIN_BOUNDARY": 2, "POI": 3,
}
TEXT_HEIGHT = 5.0
MAX_VERTICES = 100000  # spec/format.md: vuot thi server tu choi entity


def landuse_layer(value: str) -> str:
    """Ten layer ASCII cho mot gia tri `landuse`."""
    slug = re.sub(r"[^A-Z0-9]+", "_", value.upper().encode("ascii", "ignore").decode()).strip("_")
    return "LANDUSE_" + (slug or "OTHER")


def way_layer(tags) -> str | None:
    """Layer cua mot way dang duong (LWPOLYLINE ho); None neu khong phai duong."""
    highway = tags.get("highway")
    if highway:
        return "ROAD_MAJOR" if highway in MAJOR_HIGHWAYS else "ROAD_MINOR"
    if tags.get("railway"):
        return "RAILWAY"
    waterway = tags.get("waterway")
    if waterway and waterway != "riverbank":
        return "WATERWAY"
    return None


def area_layer(tags) -> str | None:
    """Layer cua mot vung (LWPOLYLINE kin)."""
    if tags.get("building", "no") != "no":
        return "BUILDING"
    landuse = tags.get("landuse")
    if (tags.get("natural") == "water" or tags.get("waterway") == "riverbank"
            or landuse in ("reservoir", "basin") or "water" in tags):
        return "WATER"
    if landuse:
        return landuse_layer(landuse)
    if tags.get("boundary") == "administrative":
        return "ADMIN_BOUNDARY"
    return None


def clean_text(value: str) -> str:
    """Bo ky tu dieu khien va `^` (DXF hieu `^` la ma dieu khien)."""
    text = "".join(" " if ord(c) < 32 or ord(c) == 127 else c for c in value)
    return text.replace("^", " ").strip()[:250]


def find_boundary(source: str, index: str):
    """Da giac ranh gioi Ha Noi (kinh/vi do) hoac None."""
    import osmium
    from shapely.geometry import MultiPolygon, Polygon

    name_filter = osmium.filter.TagFilter(*[("name", n) for n in HANOI_NAMES])
    processor = (osmium.FileProcessor(source)
                 .with_locations(index)
                 .with_areas(name_filter)
                 .with_filter(osmium.filter.EntityFilter(osmium.osm.AREA))
                 .with_filter(name_filter))
    for area in processor:
        tags = area.tags
        if tags.get("admin_level") != "4" or tags.get("boundary") != "administrative":
            continue
        polygons = []
        for outer in area.outer_rings():
            shell = [(n.lon, n.lat) for n in outer]
            holes = [[(n.lon, n.lat) for n in inner] for inner in area.inner_rings(outer)]
            polygons.append(Polygon(shell, holes))
        if polygons:
            return MultiPolygon(polygons)
    return None


class Region:
    """Phep thu "co thuoc vung khong" tren toa do kinh/vi do."""

    def __init__(self, polygon):
        import shapely

        self.shapely = shapely
        self.polygon = polygon
        shapely.prepare(polygon)
        self.min_x, self.min_y, self.max_x, self.max_y = polygon.bounds

    def has_point(self, lon: float, lat: float) -> bool:
        if not (self.min_x <= lon <= self.max_x and self.min_y <= lat <= self.max_y):
            return False
        return bool(self.shapely.contains_xy(self.polygon, lon, lat))

    def touches_line(self, points) -> bool:
        if self.has_point(*points[0]):
            return True
        xs = [p[0] for p in points]
        ys = [p[1] for p in points]
        if max(xs) < self.min_x or min(xs) > self.max_x or max(ys) < self.min_y or min(ys) > self.max_y:
            return False
        return self.polygon.intersects(self.shapely.LineString(points))

    def covers_ring(self, points) -> bool:
        """It nhat nua dien tich cua vong nam trong vung (ranh gioi hanh chinh).

        Tinh lang gieng chung canh va vung lon bao trum Ha Noi deu bi loai.
        """
        if len(points) < 4:
            return False
        ring = self.shapely.make_valid(self.shapely.Polygon(points))
        return ring.area > 0 and self.polygon.intersection(ring).area >= 0.5 * ring.area


class Collector:
    """Nhan entity, dem va ghi ra tep tam. `limit` lay mau tat dinh theo oid."""

    def __init__(self, spool, limit: int | None):
        from pyproj import Transformer

        self.transformer = Transformer.from_crs("EPSG:4326", "EPSG:32648", always_xy=True)
        self.spool = spool
        self.limit = limit
        self.heap: list = []  # (-khoa, thu tu, layer, kieu, ban ghi)
        self.sequence = 0
        self.counts: dict[tuple[str, str], int] = {}
        self.holes_dropped = 0
        self.degenerate = 0
        self.too_large = 0

    def project(self, lons, lats):
        east, north = self.transformer.transform(lons, lats)
        return [(round(e - ORIGIN_EASTING, 6), round(n - ORIGIN_NORTHING, 6))
                for e, n in zip(east, north)]

    def polyline(self, layer: str, oid_key: str, points, closed: bool) -> None:
        xy = self.project([p[0] for p in points], [p[1] for p in points])
        dedup = [xy[0]]
        for point in xy[1:]:
            if point != dedup[-1]:
                dedup.append(point)
        if closed and len(dedup) > 1 and dedup[0] == dedup[-1]:
            dedup.pop()
        if len(dedup) < (3 if closed else 2):
            self.degenerate += 1
            return
        if len(dedup) > MAX_VERTICES:
            self.too_large += 1
            return
        body = "".join(f"10\n{x!r}\n20\n{y!r}\n" for x, y in dedup)
        record = (f"100\nAcDbEntity\n8\n{layer}\n100\nAcDbPolyline\n90\n{len(dedup)}\n"
                  f"70\n{1 if closed else 0}\n{body}")
        self.add(layer, "LWPOLYLINE", oid_key, record)

    def text(self, layer: str, oid_key: str, lon: float, lat: float, value: str) -> None:
        value = clean_text(value)
        if not value:
            self.degenerate += 1
            return
        x, y = self.project([lon], [lat])[0]
        record = (f"100\nAcDbEntity\n8\n{layer}\n100\nAcDbText\n10\n{x!r}\n20\n{y!r}\n30\n0.0\n"
                  f"40\n{TEXT_HEIGHT}\n1\n{value}\n100\nAcDbText\n")
        self.add(layer, "TEXT", oid_key, record)

    def add(self, layer: str, kind: str, oid_key: str, record: str) -> None:
        oid = oid_for_way(oid_key) if isinstance(oid_key, int) else _oid(oid_key)
        record += f"1001\n{APPID}\n1000\n{oid}\n"
        if self.limit is None:
            self._write(layer, kind, record)
            return
        key = int.from_bytes(hashlib.sha256(oid_key.__str__().encode()).digest()[:8], "big")
        item = (-key, self.sequence, layer, kind, record)
        self.sequence += 1
        if len(self.heap) < self.limit:
            heapq.heappush(self.heap, item)
        elif item > self.heap[0]:
            heapq.heapreplace(self.heap, item)

    def _write(self, layer: str, kind: str, record: str) -> None:
        self.counts[(layer, kind)] = self.counts.get((layer, kind), 0) + 1
        self.spool.write(f"{kind}\n{record}\x00")

    def finish(self) -> None:
        for _key, _seq, layer, kind, record in sorted(self.heap, key=lambda item: item[1]):
            self._write(layer, kind, record)
        self.heap = []


def _oid(key: str) -> str:
    """`oid` UUID v4 tat dinh tu chuoi `osm/...` (cung cong thuc voi build_dxf)."""
    import uuid

    raw = bytearray(hashlib.sha256(key.encode("utf-8")).digest()[:16])
    raw[6] = (raw[6] & 0x0F) | 0x40
    raw[8] = (raw[8] & 0x3F) | 0x80
    return str(uuid.UUID(bytes=bytes(raw)))


def collect(source: str, region: Region, collector: Collector, index: str) -> None:
    import osmium

    processor = (osmium.FileProcessor(source)
                 .with_locations(index)
                 .with_areas()
                 .with_filter(osmium.filter.KeyFilter(*FILTER_KEYS)))
    for obj in processor:
        if obj.is_node():
            name = obj.tags.get("name")
            if name and region.has_point(obj.location.lon, obj.location.lat):
                collector.text("POI", f"osm/node/{obj.id}", obj.location.lon, obj.location.lat, name)
        elif obj.is_way():
            layer = way_layer(obj.tags)
            if layer is None:
                continue
            points = [(n.location.lon, n.location.lat) for n in obj.nodes if n.location.valid()]
            if len(points) < 2:
                collector.degenerate += 1
            elif region.touches_line(points):
                collector.polyline(layer, f"osm/way/{obj.id}", points, closed=False)
        elif obj.is_area():
            layer = area_layer(obj.tags)
            if layer is None:
                continue
            kind = "way" if obj.from_way() else "relation"
            for number, outer in enumerate(obj.outer_rings()):
                points = [(n.lon, n.lat) for n in outer]
                if layer == "ADMIN_BOUNDARY":
                    if not region.covers_ring(points):
                        continue
                elif not region.touches_line(points):
                    continue
                collector.holes_dropped += sum(1 for _ in obj.inner_rings(outer))
                suffix = "" if number == 0 else f"/{number}"
                collector.polyline(layer, f"osm/{kind}/{obj.orig_id()}{suffix}", points, closed=True)


def write_dxf(dxf_path: str, spool_path: str, layers: list[str]) -> None:
    """Ghep khung DXF cua ezdxf voi cac entity trong tep tam."""
    import ezdxf

    ezdxf.options.write_fixed_meta_data_for_testing = True
    doc = ezdxf.new("R2007")
    doc.header["$INSUNITS"] = 6
    doc.appids.add(APPID)
    for name in layers:
        doc.layers.add(name, color=LAYER_COLORS.get(name, 9))
    owner = doc.modelspace().layout_key
    buffer = io.StringIO()
    doc.write(buffer)
    skeleton = buffer.getvalue()

    seed_match = re.search(r"\$HANDSEED\n *5\n([0-9A-F]+)\n", skeleton)
    marker = re.search(r"  0\nSECTION\n  2\nENTITIES\n", skeleton)
    if seed_match is None or marker is None:
        raise RuntimeError("khung DXF cua ezdxf khong dung dang mong doi")
    handle = int(seed_match.group(1), 16)

    total = 0
    with open(spool_path, encoding="utf-8", newline="\n") as spool:
        for chunk in iter(lambda: spool.read(1 << 20), ""):
            total += chunk.count("\x00")
    head = (skeleton[:seed_match.start(1)] + format(handle + total + 1, "X")
            + skeleton[seed_match.end(1):marker.end()])

    with open(dxf_path, "w", encoding="utf-8", newline="\r\n") as out:
        out.write(head)
        with open(spool_path, encoding="utf-8", newline="\n") as spool:
            rest = ""
            for chunk in iter(lambda: spool.read(1 << 20), ""):
                records = (rest + chunk).split("\x00")
                rest = records.pop()
                for record in records:
                    kind, body = record.split("\n", 1)
                    out.write(f"0\n{kind}\n5\n{handle:X}\n330\n{owner}\n{body}")
                    handle += 1
        out.write(skeleton[marker.end():])


def convert(source: str, dxf_path: str, limit: int | None = None,
            bbox: tuple[float, float, float, float] | None = None,
            index: str = "flex_mem") -> dict:
    from shapely.geometry import box

    started = time.time()
    if bbox is None:
        polygon = find_boundary(source, index)
        if polygon is None:
            raise SystemExit("khong dung duoc ranh gioi Ha Noi; truyen --bbox tay,nam,dong,bac")
        clip = "admin_level=4"
    else:
        polygon = box(*bbox)
        clip = "bbox"
    boundary_seconds = time.time() - started

    directory = os.path.dirname(os.path.abspath(dxf_path))
    handle, spool_path = tempfile.mkstemp(suffix=".spool", dir=directory)
    try:
        with os.fdopen(handle, "w", encoding="utf-8", newline="\n") as spool:
            collector = Collector(spool, limit)
            collect(source, Region(polygon), collector, index)
            collector.finish()
        layers = sorted({layer for layer, _ in collector.counts})
        write_dxf(dxf_path, spool_path, layers)
    finally:
        os.remove(spool_path)
    return {
        "clip": clip,
        "bounds": polygon.bounds,
        "counts": collector.counts,
        "entities": sum(collector.counts.values()),
        "holes_dropped": collector.holes_dropped,
        "degenerate": collector.degenerate,
        "too_large": collector.too_large,
        "boundary_seconds": boundary_seconds,
        "seconds": time.time() - started,
    }


def format_report(stats: dict) -> str:
    lines = [f"cat theo: {stats['clip']}, khung {tuple(round(v, 4) for v in stats['bounds'])}",
             f"{'layer':<34}{'kieu':<12}{'so':>10}"]
    for (layer, kind), count in sorted(stats["counts"].items()):
        lines.append(f"{layer:<34}{kind:<12}{count:>10}")
    by_kind: dict[str, int] = {}
    for (_, kind), count in stats["counts"].items():
        by_kind[kind] = by_kind.get(kind, 0) + count
    lines.append("tong theo kieu: " + ", ".join(f"{k}={v}" for k, v in sorted(by_kind.items())))
    lines.append(f"tong entity: {stats['entities']}; lo da bo: {stats['holes_dropped']}; "
                 f"hinh suy bien bo qua: {stats['degenerate']}; qua {MAX_VERTICES} dinh: {stats['too_large']}")
    lines.append(f"thoi gian: {stats['seconds']:.1f} s (dung ranh gioi {stats['boundary_seconds']:.1f} s)")
    return "\n".join(lines)


def peak_memory_mb() -> float | None:
    """Dinh working set cua tien trinh (chi Windows)."""
    if sys.platform != "win32":
        return None
    import ctypes
    from ctypes import wintypes

    class Counters(ctypes.Structure):
        _fields_ = [("cb", wintypes.DWORD), ("PageFaultCount", wintypes.DWORD)] + [
            (name, ctypes.c_size_t) for name in (
                "PeakWorkingSetSize", "WorkingSetSize", "QuotaPeakPagedPoolUsage",
                "QuotaPagedPoolUsage", "QuotaPeakNonPagedPoolUsage",
                "QuotaNonPagedPoolUsage", "PagefileUsage", "PeakPagefileUsage")]

    counters = Counters()
    counters.cb = ctypes.sizeof(counters)
    kernel32 = ctypes.windll.kernel32
    kernel32.GetCurrentProcess.restype = wintypes.HANDLE
    psapi = ctypes.windll.psapi
    psapi.GetProcessMemoryInfo.argtypes = [wintypes.HANDLE, ctypes.POINTER(Counters), wintypes.DWORD]
    if not psapi.GetProcessMemoryInfo(kernel32.GetCurrentProcess(), ctypes.byref(counters), counters.cb):
        return None
    return counters.PeakWorkingSetSize / (1024 * 1024)


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Dung DXF tu tep OSM (.osm.pbf).")
    parser.add_argument("source", help="tep .osm.pbf (chi doc)")
    parser.add_argument("dxf", help="duong dan DXF se ghi")
    parser.add_argument("--limit", type=int, help="giu toi da N entity (lay mau tat dinh)")
    parser.add_argument("--bbox", help="tay,nam,dong,bac thay cho ranh gioi hanh chinh")
    parser.add_argument("--index", default="flex_mem",
                        help="kho toa do node cua pyosmium, vi du sparse_file_array,<tep>")
    args = parser.parse_args(argv)
    if args.limit is not None and args.limit < 1:
        parser.error("--limit phai >= 1")
    bbox = None
    if args.bbox:
        bbox = tuple(float(v) for v in args.bbox.split(","))
        if len(bbox) != 4:
            parser.error("--bbox can 4 so")
    stats = convert(args.source, args.dxf, args.limit, bbox, args.index)
    print(format_report(stats))
    peak = peak_memory_mb()
    if peak is not None:
        print(f"bo nho dinh: {peak:.0f} MB")
    print(f"tep: {args.dxf} ({os.path.getsize(args.dxf) / 1e6:.1f} MB)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
