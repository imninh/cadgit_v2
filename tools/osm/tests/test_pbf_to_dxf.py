"""Test cho tools/osm/pbf_to_dxf.py.

Du lieu la FIXTURE tu dung (mot vung vuong gia lap ten "Thành phố Hà Nội"),
khong phai du lieu that. Khong goi mang. Can them `osmium` va `shapely`.
"""
import os
import sys

import pytest

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", ".."))
sys.path.insert(0, os.path.join(ROOT, "tools", "osm"))
import build_dxf
import pbf_to_dxf

# Vung 0.1 do quanh Ha Noi; "ngoai" nam o kinh do 106.5.
NODES: list[str] = []
WAYS: list[str] = []
RELATIONS: list[str] = []


def node(number, lon, lat, **tags):
    body = "".join(f'<tag k="{k}" v="{v}"/>' for k, v in tags.items())
    NODES.append(f'<node id="{number}" version="1" lon="{lon}" lat="{lat}">{body}</node>')


def way(number, refs, **tags):
    body = "".join(f'<nd ref="{r}"/>' for r in refs)
    body += "".join(f'<tag k="{k}" v="{v}"/>' for k, v in tags.items())
    WAYS.append(f'<way id="{number}" version="1">{body}</way>')


def relation(number, members, **tags):
    body = "".join(f'<member type="way" ref="{r}" role="{role}"/>' for r, role in members)
    body += "".join(f'<tag k="{k}" v="{v}"/>' for k, v in tags.items())
    RELATIONS.append(f'<relation id="{number}" version="1">{body}</relation>')


def square(first, lon, lat, size):
    for offset, (dx, dy) in enumerate(((0, 0), (size, 0), (size, size), (0, size))):
        node(first + offset, lon + dx, lat + dy)
    return [first, first + 1, first + 2, first + 3, first]


def build_fixture() -> str:
    del NODES[:], WAYS[:], RELATIONS[:]
    way(100, square(10, 105.80, 21.00, 0.1))
    relation(1000, [(100, "outer")], type="boundary", boundary="administrative",
             admin_level="4", name="Thành phố Hà Nội")
    # Vung lon bao trum Ha Noi: diem dai dien nam trong Ha Noi nhung khong duoc lay.
    way(110, square(90, 105.75, 20.95, 0.2))
    relation(1002, [(110, "outer")], type="boundary", boundary="administrative",
             admin_level="3", name="Vung bao ngoai")
    way(101, square(20, 105.81, 21.01, 0.001), building="yes")
    way(102, square(30, 106.50, 21.01, 0.001), building="yes")  # ngoai vung
    way(103, square(40, 105.82, 21.02, 0.01))
    way(104, square(50, 105.822, 21.022, 0.002))
    relation(1001, [(103, "outer"), (104, "inner")], type="multipolygon", natural="water")
    way(105, square(60, 105.84, 21.04, 0.002), landuse="farm land")
    node(70, 105.85, 21.05)
    node(71, 105.86, 21.05)
    way(106, [70, 71], highway="primary")
    way(107, [70, 71], highway="residential")
    way(108, [70, 71], railway="rail")
    way(109, [70, 71], waterway="stream")
    node(80, 105.87, 21.06, name="Quán ^ Cà phê")
    node(81, 106.60, 21.06, name="Ngoài vùng")
    items = NODES + WAYS + RELATIONS
    return ('<?xml version="1.0" encoding="UTF-8"?>\n<osm version="0.6">\n'
            + "\n".join(sorted(items, key=_order)) + "\n</osm>\n")


def _order(item):
    kind = {"<nod": 0, "<way": 1, "<rel": 2}[item[:4]]
    return kind, int(item.split('id="')[1].split('"')[0])


@pytest.fixture(scope="module")
def source(tmp_path_factory):
    path = tmp_path_factory.mktemp("pbf") / "fixture.osm"
    path.write_text(build_fixture(), encoding="utf-8")
    return str(path)


def read(path):
    import ezdxf

    doc = ezdxf.readfile(path)
    auditor = doc.audit()
    assert not auditor.has_errors, [str(e) for e in auditor.errors]
    return doc


def test_layers_counts_and_holes(source, tmp_path):
    dxf = str(tmp_path / "out.dxf")
    stats = pbf_to_dxf.convert(source, dxf)
    assert stats["clip"] == "admin_level=4"
    assert stats["counts"] == {
        ("ADMIN_BOUNDARY", "LWPOLYLINE"): 1,
        ("BUILDING", "LWPOLYLINE"): 1,
        ("LANDUSE_FARM_LAND", "LWPOLYLINE"): 1,
        ("POI", "TEXT"): 1,
        ("RAILWAY", "LWPOLYLINE"): 1,
        ("ROAD_MAJOR", "LWPOLYLINE"): 1,
        ("ROAD_MINOR", "LWPOLYLINE"): 1,
        ("WATER", "LWPOLYLINE"): 1,
        ("WATERWAY", "LWPOLYLINE"): 1,
    }
    assert stats["holes_dropped"] == 1
    doc = read(dxf)
    assert doc.dxfversion == "AC1021"
    assert doc.header["$INSUNITS"] == 6
    entities = list(doc.modelspace())
    assert len(entities) == 9
    assert len({e.dxf.handle for e in entities}) == 9
    by_layer = {e.dxf.layer: e for e in entities}
    assert by_layer["BUILDING"].closed and len(by_layer["BUILDING"]) == 4
    assert not by_layer["ROAD_MAJOR"].closed
    assert by_layer["POI"].dxf.text == "Quán   Cà phê"
    assert by_layer["BUILDING"].get_xdata("CADGIT")[0].value == build_dxf.oid_for_way(101)


def test_coordinates_match_build_dxf(source, tmp_path):
    from pyproj import Transformer

    dxf = str(tmp_path / "out.dxf")
    pbf_to_dxf.convert(source, dxf)
    building = next(e for e in read(dxf).modelspace() if e.dxf.layer == "BUILDING")
    transformer = Transformer.from_crs("EPSG:4326", "EPSG:32648", always_xy=True)
    x, y = list(building.vertices())[0]
    assert (x, y) == pytest.approx(build_dxf.project(transformer, 105.81, 21.01), abs=1e-6)


def test_limit_is_deterministic_sample(source, tmp_path):
    first, second = str(tmp_path / "a.dxf"), str(tmp_path / "b.dxf")
    stats = pbf_to_dxf.convert(source, first, limit=4)
    pbf_to_dxf.convert(source, second, limit=4)
    assert stats["entities"] == 4
    assert open(first, "rb").read() == open(second, "rb").read()
    assert len(read(first).modelspace()) == 4


def test_bbox_fallback(source, tmp_path):
    dxf = str(tmp_path / "bbox.dxf")
    stats = pbf_to_dxf.convert(source, dxf, bbox=(106.4, 21.0, 106.7, 21.1))
    assert stats["clip"] == "bbox"
    assert stats["counts"] == {("BUILDING", "LWPOLYLINE"): 1, ("POI", "TEXT"): 1}
