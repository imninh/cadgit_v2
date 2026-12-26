# Nguồn dữ liệu

## Fixture DXF do AutoCAD lưu

`client/CadGit.Dxf.Tests/fixtures/acad-mini.dxf` (81 KB): **tự vẽ hoàn toàn**
bằng AutoCAD 2024 (`accoreconsole.exe`) từ bản vẽ trống do `cadgit init` tạo. Không
dùng template hay nội dung mẫu nào của Autodesk. Nội dung: 2 Line + 1 Circle ở
model space, một block `NHAN` chứa POLYLINE kiểu cũ (từ `3DPOLY`), 1 INSERT,
2 XRECORD gắn vào named object dictionary; DICTIONARY do AutoCAD tự tạo. File
giữ các mục OBJECTS/DICTIONARY/XRECORD và BLOCKS/POLYLINE mà netDxf không giữ
hết — đúng trường hợp cơ chế `lossy_write` bảo vệ, và để test `import`
(`--explode-blocks`) còn ý nghĩa. Đơn vị inch. Dùng tự do cho kiểm thử trong
repo này.

## Ghi công

Hình học: **© OpenStreetMap contributors, giấy phép ODbL 1.0**
(`https://www.openstreetmap.org/copyright`).
Ai dùng lại dữ liệu trong `data/osm/` phải ghi công tương tự theo ODbL.

## Snapshot

Tải một lần ngày 2026-10-28T13:21:43Z bằng `tools/osm/fetch.py` từ
Overpass API (`https://overpass-api.de/api/interpreter`, `User-Agent`
`cadgit-osm-fetch/1.0`), khung HUST
nam 21.000, tây 105.840, bắc 21.010, đông 105.852:

| Tệp | Ngày snapshot (UTC) | Way | building | highway | Byte | SHA-256 |
|---|---|---|---|---|---|---|
| `hust-2020.json` | 2020-06-01 | 407 | 90 | 317 | 204304 | `d1756fb34fab6aff9a34cef114ac9b9a779e0401dccd23840ad5c8be55e6194c` |
| `hust-2023.json` | 2023-06-01 | 821 | 280 | 541 | 477457 | `94e6c88668e175909814b95397a932b64cb98b94b987c20394a0f1ef65346cad` |
| `hust-2025.json` | 2025-06-01 | 2142 | 1363 | 779 | 1142958 | `c91669f3db87394b7eabf6b7eacca0738c3f603fc58ca25ca76b9d48b9c33e13` |

Câu truy vấn (mỗi ngày một lần, `[date:"<ngày>T00:00:00Z"]` để lấy dữ liệu
lịch sử):

```text
[out:json][timeout:180][date:"2020-06-01T00:00:00Z"];
(
  way["building"](21.0,105.84,21.01,105.852);
  way["highway"](21.0,105.84,21.01,105.852);
);
out geom;
```

(truy vấn đầy đủ từng ngày nằm trong `data/osm/manifest.json`, kèm
endpoint đã dùng, thời điểm tải và SHA-256. Năm sau nhiều way hơn năm
trước, đúng kỳ vọng ở vùng đang đô thị hóa.)

## Biến đổi sang tọa độ bản vẽ

`tools/osm/build_dxf.py`: chiếu lon/lat sang UTM 48N (EPSG:32648,
`always_xy=True`), trừ gốc cố định đông 580000.0, bắc 2320000.0 (mọi tọa
độ bản vẽ dương và nhỏ hơn ~5000 m), đơn vị `m` (`$INSUNITS = 6`), làm
tròn 6 chữ số thập phân. Building thành LWPOLYLINE đóng (layer `NHA`),
highway thành LWPOLYLINE mở (layer `DUONG`). `oid` tất định từ id OSM nên
cùng một tòa nhà giữ `oid` qua ba năm.

## Cái gì thật, cái gì dàn dựng

- **Thật:** mọi hình học (vị trí, số đỉnh từng tòa nhà, từng đoạn đường
  theo từng năm), số lượng object, quan hệ "cùng tòa nhà qua các năm".
- **Dàn dựng:** phép chiếu sang tọa độ bản vẽ; việc phân vai người dùng
  (`tham-do`, `thiet-ke`, `quan-ly`), tổ chức `mo-than-a`, team, repo;
  tình huống xung đột (hai nhánh cùng sửa nhà OSM way 36732335, mỗi bên
  đưa vào một phiên bản thật của năm khác) và cách giải (`--take-theirs`
  lấy bản 2025); nhánh `phuong-an-b`.

## Kho chung `mo-than-a/du-an`

Kho chung được dựng từ **cùng các snapshot OSM** ở
trên (`data/osm/`, ODbL, ghi công như phần "Ghi công"): layer `HIEN_TRANG_NHA`,
`HIEN_TRANG_DUONG` lấy từ snapshot 2020 (team tham-do), `THIET_KE_NHA`,
`THIET_KE_DUONG` lấy từ snapshot 2025 (team thiet-ke). Hình học là OSM thật;
việc gán nhãn "hiện trạng" và "thiết kế" là **dữ liệu demo**, không phải hồ sơ
thiết kế thật. oid của layer thiết kế dùng thêm muối `thiet-ke` để không trùng
oid của layer hiện trạng.

## Dữ liệu của gói Docker demo

`deploy/demo/demo-data.jsonl.gz` xuất từ DB `cadgit_demo` bằng
`npm run export:demo` (ở `server/`), nên hình học của ba kho `mo-than-a/hien-trang`,
`mo-than-a/thiet-ke`, `mo-than-a/du-an` vẫn là OSM thật (ODbL, ghi công như phần
"Ghi công"), cộng vài object vẽ thêm khi thử plugin (nhà kho, bể nước; các commit
"smoke", "Kiểm P5-19"). Kho `tham-do/pr-thu-p7-02` là **dữ liệu thử tự dựng** để
xem giao diện pull request.

## Bộ dữ liệu cỡ lớn toàn Hà Nội

Không commit vào repo. Nguồn: tệp `vietnam-261221.osm.pbf` của Geofabrik
(`https://download.geofabrik.de/asia/vietnam.html`), © OpenStreetMap
contributors, giấy phép ODbL 1.0. Dựng DXF bằng `tools/osm/pbf_to_dxf.py`
(xem `tools/osm/README.md`); tệp dẫn xuất để ngoài repo.
