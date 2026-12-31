# cadgit

cadgit là hệ thống quản lý phiên bản cho bản vẽ AutoCAD, làm việc theo cách của Git. Mỗi đối tượng trong bản vẽ (đường thẳng, đa tuyến, chữ…) có phiên bản riêng, thay vì lưu lại cả file DWG sau mỗi lần sửa. Nhờ đó có thể xem ai đã sửa đối tượng nào, so hai phiên bản ngay trên bản đồ, và gộp phần việc của nhiều người trên cùng một bản vẽ.

![So sánh hai phiên bản trên web](paper-figures/data/screens/web-commit.png)

Kho này gồm toàn bộ mã nguồn của hệ thống và mã vẽ các hình trong bài báo *cadgit: Object-Level Version Control and Collaboration for AutoCAD Drawings*.

Nhánh `main` là bản mới nhất. Bài báo mô tả bản được gắn nhãn [`et4250e`](https://github.com/imninh/cadgit_v2/tree/et4250e). Từ đó đến nay cadgit có thêm khối (block), gộp riêng hình dạng và từng thuộc tính, và chỉ vẽ lại những ô bản đồ có thay đổi. Mã vẽ hình giống nhau ở cả hai bản.

| Bạn muốn | Xem mục | Cần cài |
|---|---|---|
| Vẽ lại các hình trong bài báo | [1](#1-vẽ-lại-các-hình-trong-bài-báo) | Python 3.10 trở lên |
| Chạy thử cả hệ thống trên web | [2](#2-chạy-thử-hệ-thống-bằng-docker) | Docker Desktop |
| Dùng trong AutoCAD hoặc bằng dòng lệnh | [3](#3-plugin-autocad-và-dòng-lệnh) | .NET SDK 10, AutoCAD 2021–2024 cho plugin |
| Chạy từ mã nguồn, chạy bộ kiểm thử | [4](#4-chạy-từ-mã-nguồn-và-kiểm-thử) | Node.js 24, Docker Desktop |

## 1. Vẽ lại các hình trong bài báo

Không cần chạy cadgit và không cần AutoCAD. Dữ liệu đã nằm sẵn trong `paper-figures/data/`.

```sh
cd paper-figures
pip install -r requirements.txt
python run_all.py
```

Lệnh cuối vẽ cả 8 hình trong khoảng một phút, lưu PDF và PNG vào `paper-figures/figures/`. Mỗi hình cũng chạy riêng được, ví dụ `python fig5_merge.py`; các số dùng trong bài được in ra màn hình.

| Hình trong bài | File | Cách tạo |
|---|---|---|
| Fig. 1. Các thành phần của cadgit | `fig1_architecture.py` | sơ đồ |
| Fig. 2. Hai commit sau khi sửa một đối tượng | `fig2_model.py` | sơ đồ |
| Fig. 3. Thay đổi quanh Đại học Bách khoa Hà Nội, 2020–2023 | `fig3_history.py` | tính từ dữ liệu bản đồ thật |
| Fig. 4. Giao diện khi sử dụng | `fig4_interface.py` | ghép ảnh chụp màn hình |
| Fig. 5. Xác suất hai người sửa trùng cần chọn tay | `fig5_merge.py` | mô phỏng, seed cố định |
| Fig. 6. Dung lượng gửi đi của một lần push | `fig6_payload.py` | tính toán và số đo |
| Fig. 7. Thời gian một lần push | `fig7_pushtime.py` | số đo |
| Fig. 8. Thời gian các thao tác | `fig8_operations.py` | số đo |

Các hình "số đo" được vẽ từ kết quả đã đo và lưu trong `data/`; chạy lại chỉ vẽ lại hình, không đo lại. Script đã dùng để đo thời gian push nằm trong `paper-figures/measure/` và cần một máy chủ cadgit đang chạy. Xem thêm [paper-figures/README.md](paper-figures/README.md).

## 2. Chạy thử hệ thống bằng Docker

Mở Docker Desktop, rồi chạy ở thư mục gốc của kho:

```sh
docker compose -f docker-compose.demo.yml up -d --build
docker compose -f docker-compose.demo.yml logs seed
```

Lần đầu mất vài phút để tải và dựng image. Lệnh thứ hai in ra địa chỉ web (mặc định <http://localhost:3480>) cùng tài khoản và mật khẩu thử, sinh ngẫu nhiên trên máy bạn. Dữ liệu có sẵn là bản đồ OpenStreetMap khu Đại học Bách khoa Hà Nội.

Nên đăng nhập bằng `quan-ly` rồi xem:

- `mo-than-a/hien-trang`: lịch sử nhiều năm, nhánh và merge. Mở tab Commit, chọn một commit để thấy thay đổi trên bản đồ.
- `mo-than-a/du-an`: nhiều đội cùng làm trên các lớp khác nhau.

Đăng nhập bằng `tham-do` để xem `tham-do/khao-sat-diem`: các pull request mẫu, trong đó có xung đột.

```sh
docker compose -f docker-compose.demo.yml down       # tắt, giữ dữ liệu
docker compose -f docker-compose.demo.yml down -v    # tắt và xóa dữ liệu, lần sau về trạng thái ban đầu
```

Nếu cổng 3480 hoặc 3481 đã có chương trình khác dùng, tạo file `.env` ở thư mục gốc với hai dòng `CADGIT_DEMO_PORT=8090` và `CADGIT_DEMO_MAIL_PORT=8091`, rồi chạy lại. Gói này chỉ dùng để xem thử trên máy cá nhân, không dùng làm máy chủ thật.

## 3. Plugin AutoCAD và dòng lệnh

**Plugin** chạy trên AutoCAD 2021–2024 (đã kiểm thử với AutoCAD 2024). Build và đóng gói bằng PowerShell:

```powershell
dotnet build client\CadGit.AutoCAD -c Release
powershell -ExecutionPolicy Bypass -File scripts\package-plugin.ps1
```

Chép thư mục `dist\cadgit.bundle` vào `%APPDATA%\Autodesk\ApplicationPlugins\` rồi mở lại AutoCAD. Plugin chưa ký số nên AutoCAD sẽ hỏi trước khi nạp, và Windows có bật Smart App Control có thể chặn.

Để kết nối, tạo token trên web (menu người dùng, mục Token), gõ `CG_CONFIG` để nhập địa chỉ máy chủ và `CG_LOGIN` để nhập token.

| Việc | Lệnh trong AutoCAD |
|---|---|
| Kết nối | `CG_CONFIG`, `CG_LOGIN`, `CG_LOGOUT` |
| Tạo kho, tải kho, theo dõi lớp | `CG_INIT`, `CG_CLONE`, `CG_ADD`, `CG_UNTRACK` |
| Xem thay đổi và lưu phiên bản | `CG_STATUS`, `CG_COMMIT`, `CG_REVERT` |
| Xem lịch sử, so sánh | `CG_LOG`, `CG_DIFF`, `CG_BLAME` |
| Đồng bộ, giải xung đột | `CG_FETCH`, `CG_PULL`, `CG_PUSH`, `CG_RESOLVE` |
| Nhánh | `CG_BRANCH`, `CG_SWITCH`, `CG_MERGE` |
| Khác | `CG_PANEL`, `CG_CLEANUP`, `CADGIT` (gõ kiểu Git, ví dụ `CADGIT status`) |

**Dòng lệnh** làm việc với file DXF, không cần AutoCAD. Ví dụ với gói Docker ở mục 2:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\cadgit.ps1 login --server http://localhost:3480 --token <token>
powershell -ExecutionPolicy Bypass -File scripts\cadgit.ps1 clone mo-than-a/hien-trang
powershell -ExecutionPolicy Bypass -File scripts\cadgit.ps1 --help
```

`scripts\publish-cli.ps1` tạo bản `cadgit` chạy độc lập cho Windows và Linux.

## 4. Chạy từ mã nguồn và kiểm thử

Chép `.env.example` thành `.env`, điền `POSTGRES_PASSWORD` và `DB_PASSWORD` (cùng một giá trị) và `SESSION_SECRET` (ít nhất 32 ký tự). Sau đó, mỗi khối dưới đây bắt đầu từ thư mục gốc:

```powershell
docker compose up -d --wait db mailpit
```

```powershell
cd core-ts; npm ci; npm run build
```

```powershell
cd server; npm ci; npm run migrate; npm run build; node dist/index.js
```

```powershell
cd web; npm ci; npm run dev
```

Máy chủ chạy ở <http://127.0.0.1:3400>, web ở <http://localhost:5180>. Thư xác thực khi đăng ký tài khoản nằm ở hộp thư thử <http://127.0.0.1:8025>.

| Kiểm thử | Lệnh |
|---|---|
| Lõi TypeScript | `cd core-ts; npm test` |
| Máy chủ (cần `db` và `mailpit` đang chạy) | `cd server; npm test` |
| Web | `cd web; npm test` |
| Thư viện C# (chạy trong Docker) | `powershell -ExecutionPolicy Bypass -File scripts\test-csharp.ps1` |
| Từ dòng lệnh C# tới máy chủ thật | `powershell -ExecutionPolicy Bypass -File scripts\e2e.ps1` |

## Kiến trúc

```text
AutoCAD + plugin CG_* ─┐
                       ├── HTTP ──► máy chủ (Node.js, Express) ──► PostgreSQL + PostGIS
dòng lệnh cadgit ──────┘                      ▲
                                              │
                                 web (React, OpenLayers)
```

Mỗi đối tượng được đưa về một dạng JSON chuẩn rồi băm SHA-256; hai đối tượng giống nhau luôn có cùng mã băm. Một commit trỏ tới cây các mã băm và tới commit cha. Khi push, chỉ những phần máy chủ chưa có mới được gửi đi. Khi hai người cùng làm, cadgit gộp ba chiều theo từng đối tượng: phần sửa ở các đối tượng khác nhau được gộp tự động, còn trên cùng một đối tượng thì lớp, hình dạng và từng thuộc tính được gộp riêng. Người dùng chỉ phải chọn khi hai bên sửa cùng một phần theo hai cách khác nhau, hoặc khi một bên xóa đối tượng mà bên kia sửa.

Quy tắc này được viết hai lần, bằng C# cho plugin và dòng lệnh, bằng TypeScript cho máy chủ và web. Cả hai cùng được kiểm bằng bộ mẫu trong `spec/vectors/`.

| Thư mục | Nội dung |
|---|---|
| `client/` | C#: thư viện lõi, plugin AutoCAD, dòng lệnh, đọc ghi DXF và các bài kiểm thử |
| `core-ts/` | TypeScript: băm, so sánh, gộp ba chiều |
| `server/` | API, phân quyền, pull request, dựng ô bản đồ |
| `web/` | giao diện web, tiếng Việt và tiếng Anh |
| `spec/` | đặc tả định dạng, giao thức, API và bộ mẫu kiểm thử |
| `paper-figures/` | mã và dữ liệu vẽ hình của bài báo |
| `data/`, `tools/osm/` | dữ liệu OpenStreetMap và công cụ dựng DXF từ dữ liệu này |
| `deploy/`, `scripts/` | dữ liệu gói Docker, script đóng gói và kiểm thử |

## Giới hạn hiện tại

- Quản lý phiên bản 11 kiểu đối tượng: Line, Point, Circle, Arc, Ellipse, LWPolyline, Polyline 2D và 3D, Text, MText và khối chèn (BlockReference). Khối lồng nhau, khối động và khối có thuộc tính chưa được hỗ trợ. Các kiểu khác được cảnh báo và giữ nguyên trong bản vẽ.
- Khi hai bên cùng sửa hình dạng của một đối tượng theo hai cách khác nhau, cadgit không trộn hình mà yêu cầu chọn một bản hoặc giữ cả hai.
- Máy chủ không nhận force push, nên lịch sử đã đẩy lên không bị ghi đè.
- Chưa hỗ trợ AutoCAD 2025 trở lên.

## Nguồn dữ liệu và ghi công

Dữ liệu bản đồ © OpenStreetMap contributors, giấy phép [ODbL 1.0](https://opendatacommons.org/licenses/odbl/); chi tiết trong [data/SOURCES.md](data/SOURCES.md). Ý tưởng quản lý phiên bản theo từng đối tượng, tùy chỉnh hiển thị theo lớp và dựng vector tile ở máy chủ tham khảo từ dự án GeoVCS, được phép dùng lại.
