# Code tạo hình cho bài "cadgit: Object-Level Version Control and Collaboration for AutoCAD Drawings"

Cần Python 3.10 trở lên.

```
pip install -r requirements.txt
python run_all.py
```

`run_all.py` vẽ lại cả 8 hình trong khoảng 20 giây đến 1 phút và lưu vào `figures/` (PDF và PNG). Mỗi file cũng chạy riêng được, ví dụ `python fig5_merge.py`; số liệu dùng trong bài được in ra màn hình. Bộ sinh số ngẫu nhiên có seed cố định nên kết quả lặp lại được.

| Trong bài | File | Loại |
|---|---|---|
| Fig. 1, kiến trúc cadgit | `fig1_architecture.py` | sơ đồ |
| Fig. 2, cây băm và hai commit | `fig2_model.py` | sơ đồ |
| Fig. 3, thay đổi thật quanh Bách khoa 2020 đến 2023 | `fig3_history.py` | tính từ dữ liệu thật |
| Fig. 4, màn hình cadgit | `fig4_interface.py` | ghép ảnh chụp màn hình |
| Fig. 5, xác suất xung đột khi hai người cùng sửa | `fig5_merge.py` | mô phỏng |
| Fig. 6, dung lượng một lần push | `fig6_payload.py` | tính toán và đo thật |
| Fig. 7, thời gian push | `fig7_pushtime.py` | đo thật |
| Fig. 8, thời gian các thao tác | `fig8_operations.py` | đo thật |

File dùng chung: `drawing.py` (dạng chuẩn, mã băm và cây của cadgit), `merge.py` (luật gộp ba chiều, chạy `python merge.py` để kiểm với 29 mẫu của dự án), `style.py`.

Dữ liệu trong `data/` (bản đồ © OpenStreetMap contributors, giấy phép ODbL):

- `drawing.jsonl.gz`: bản vẽ Hà Nội 50.000 đối tượng.
- `hust-2020.json`, `hust-2023.json`: khu vực Bách khoa ở hai thời điểm.
- `merge_vectors.json`: 29 mẫu gộp dùng chung cho bản C# và TypeScript của cadgit.
- `measured_push.json`, `measured_push_fixed.json`: các lần push thật trước và sau khi thêm bước so cây.
- `operations.json`: thời gian đo thật của các thao tác.
- `file_sizes.json`: kích thước cùng bản vẽ khi lưu DXF và DWG.
- `screens/`: ảnh chụp cadgit đang chạy.

Thư mục `measure/` là script đã đo các lần push. Nó cần máy chủ cadgit đang chạy và không cần để vẽ hình.
