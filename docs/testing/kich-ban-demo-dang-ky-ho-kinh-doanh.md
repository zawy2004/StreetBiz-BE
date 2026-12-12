# Kịch bản kiểm thử và demo: quy trình đăng ký hộ kinh doanh (Mẫu số 1)

Dùng để tự kiểm thử trước buổi bảo vệ và để trình diễn trước hội đồng.

- DB: dựng từ `db/StreetBiz_SQL_Server.sql` và `db/StreetBiz_Demo_Seed.sql`.
- Mật khẩu mọi tài khoản: `Password123!`
- Bản kỹ thuật (kết quả test tự động, ma trận phân quyền): [registration-e2e-scenarios.md](registration-e2e-scenarios.md), [registration-permission-matrix.md](registration-permission-matrix.md).

---

## 0. Chuẩn bị (làm trước buổi demo khoảng 15 phút)

### 0.1 Dựng lại DB và chạy hệ thống

~~~powershell
cd StreetBiz-BE
./scripts/setup-local-db.ps1 -Recreate          # xoá và dựng lại StreetBizDB, có seed demo
dotnet run --project src/StreetBiz.API --launch-profile https
# cửa sổ khác:
cd ../StreetBiz-FE; npm run dev
~~~

Kết quả đúng khi dựng DB: `tables=102 triggers=9 views=2 migrations=6`, `accounts=63 registrations=45`.

> Mỗi tài khoản chỉ được có **một** hồ sơ còn hiệu lực (BR-06). Diễn tập xong, phải chạy lại
> `-Recreate` trước buổi thật để các tài khoản demo trống trở lại.

### 0.2 Mở sẵn trình duyệt

Dùng cửa sổ ẩn danh hoặc profile riêng cho từng vai, để không phải đăng xuất và đăng nhập liên tục:

| Cửa sổ | Tài khoản | Vai |
| --- | --- | --- |
| A | `0905109001` (sau đó lần lượt `…002`, `…003`, `…004`) | Hộ kinh doanh |
| B | `0983000005` | Cán bộ **một cửa** (RECEPTION) |
| C | `0983000004` | **Chuyên viên** thẩm định (SPECIALIST) |
| D | `0983000006` | **Lãnh đạo** phường (APPROVER) |

Muốn rút gọn thì dùng `0983000001` cho cả B, C, D vì tài khoản này giữ cả 3 chức năng. Khi đó
không còn thể hiện được việc tách nhiệm vụ.

### 0.3 Tài liệu mẫu cần có trên máy

- **Ảnh CCCD mặt trước và mặt sau** (JPG/PNG, ≤ 5 MB). OCR do FPT.AI đọc nên cần ảnh thẻ thật,
  rõ nét. Chỉ dùng thẻ của thành viên nhóm và phải được người đó đồng ý.
- **Biên bản họp thành viên hộ gia đình** (PDF hoặc ảnh bất kỳ), cho kịch bản 2.
- Nếu OCR không đọc được (ảnh mờ hoặc mất mạng), người dùng vẫn tự gõ được các trường. Phường demo
  (Hải Châu) chưa bật bắt buộc Mẫu số 1 nên thiếu số định danh chỉ hiện **cảnh báo**, vẫn nộp được.

### 0.4 Câu mở đầu nên nói với hội đồng

> "Hệ thống **không** kết nối VNeID, CSDL quốc gia về dân cư, hệ thống đăng ký hộ kinh doanh hay
> hệ thống thuế thật. Danh tính được điền sẵn từ ảnh căn cước bằng OCR; người dân phải soát và xác
> nhận; cán bộ phường đối chiếu bản chính. Mọi Giấy chứng nhận, mã số hộ, giấy phép vỉa hè đều là
> **bản mô phỏng**, in dòng *"Bản mô phỏng phục vụ đồ án – không có giá trị pháp lý"*. Thanh toán
> chỉ dùng payOS môi trường thử. Selfie/liveness là tùy chọn, không bắt buộc."

---

## 1. Luồng demo chính cho hội đồng (khoảng 12 phút)

| Thời lượng | Nội dung | Mục |
| --- | --- | --- |
| 6 phút | Kịch bản 1: hồ sơ cá nhân đi trọn 4 bước, mỗi bước một cán bộ, đến khi có Giấy chứng nhận mô phỏng và lên cấp 3 | §2 |
| 2 phút | Kịch bản 5: một người không thể đứng tên hai hộ (HKD-03) | §6 |
| 2 phút | Kịch bản 3: người bán rong, không phải đăng ký, xác nhận ngay | §4 |
| 2 phút | Kịch bản 4 (rút gọn): phường yêu cầu bổ sung, dân sửa và gửi lại | §5 |
| Nếu còn giờ | Kịch bản 2: hộ gia đình 3 người, thiếu biên bản họp thì bị chặn | §3 |

Muốn tiết kiệm thời gian trên sân khấu thì **làm trước** kịch bản 2 và 4 đến gần cuối, lúc demo
chỉ mở ra cho xem.

---

## 2. Kịch bản 1: cá nhân, cửa hàng cố định, đăng ký mới, đến APPROVED và cấp 3

**Tài khoản:** hộ `0905109001`, một cửa `0983000005`, chuyên viên `0983000004`, lãnh đạo `0983000006`.

| # | Vai | Thao tác trên màn hình | Kết quả mong đợi | Lời thuyết minh gợi ý |
| --- | --- | --- | --- | --- |
| 1.1 | Hộ | **Đăng ký kinh doanh**, chọn **"Đăng ký hộ kinh doanh mới"** và **"Cửa hàng cố định"**, bấm **Tiếp tục** | Sang bước chủ hộ | "Ba lối vào: đăng ký mới, đã có giấy chứng nhận, bán rong không phải đăng ký." |
| 1.2 | Hộ | Chọn **Cá nhân**. Bấm **Quét CCCD [AI]**, tải ảnh mặt trước rồi mặt sau | Họ tên, ngày sinh, giới tính, nơi thường trú được điền sẵn, có nhãn **"AI đọc – cần kiểm tra"** | "AI chỉ gợi ý; người dân phải soát lại." |
| 1.3 | Hộ | Sửa nếu sai, nhập **Nơi ở hiện tại**, đánh dấu cam kết ATTP, bấm **Tiếp tục** | | |
| 1.4 | Hộ | Bước chi tiết: tên hộ (vd "Cơm gà Cô Lan"), địa chỉ **2 cấp** "12 Lê Lợi, Phường Hải Châu, Đà Nẵng" (không ghi quận), ngành nghề có mã cấp 4 (5610), vốn, số lao động | Hiện bản xem trước Mẫu số 1 | "Địa chỉ theo đơn vị hành chính mới, không còn cấp quận (HKD-05)." |
| 1.5 | Hộ | Bước giấy tờ: kiểm tra đủ giấy tờ, đánh dấu **"Tôi xin cam kết"**, bấm **Nộp hồ sơ** | Thông báo **"Đã nộp hồ sơ đăng ký"**. Trạng thái **Đã nộp** (SUBMITTED) | |
| 1.6 | Một cửa | **Hộp duyệt**, mở hồ sơ vừa nộp, bấm **Tiếp nhận hồ sơ** | **"Đã tiếp nhận hồ sơ"**. Có số biên nhận và hạn giải quyết theo ngày làm việc | "Hạn tính theo lịch làm việc, đã trừ ngày nghỉ lễ." |
| 1.7 | Lãnh đạo | Mở hồ sơ, bấm **Phân công**, chọn chuyên viên Phan Văn Đức | **"Đã phân công thẩm định"** | "Một cửa không phân công được; chuyên viên chỉ tự nhận, không giao cho người khác." |
| 1.8 | Chuyên viên | Mục **Xác minh danh tính**: ghi chú "Đã đối chiếu bản chính CCCD tại UBND phường", bấm **Xác nhận đã đối chiếu CCCD** | Danh tính đã xác minh | "Đây là bước bắt buộc: cán bộ đối chiếu **bản chính**, không phải hệ thống tự xác minh." |
| 1.9 | Chuyên viên | Chọn **"Hồ sơ hợp lệ, đủ điều kiện cấp Giấy chứng nhận…"**, nhập ý kiến, bấm **Ghi ý kiến, chuyển lãnh đạo** | **"Đã ghi ý kiến thẩm định"**. Hồ sơ sang **Chờ phê duyệt** | |
| 1.10 | Lãnh đạo | (Tùy chọn) **Ghi nhận lệ phí**, chọn **miễn** hoặc nhập số biên lai | **"Đã ghi nhận lệ phí."** | "Phường demo không thu lệ phí online; nếu bật, dân trả qua payOS môi trường thử." |
| 1.11 | Lãnh đạo | Chọn **Phê duyệt**, lý do "Đồng ý cấp", xác nhận | **"Đã phê duyệt hồ sơ"**. Trạng thái **Chờ mã số thuế** | |
| 1.12 | (hệ thống) | Đợi khoảng **20–35 giây**, tải lại trang | **Đã duyệt** (APPROVED). Có mã số hộ dạng `SIM##########` | "Cơ quan thuế được mô phỏng, trả mã sau khoảng 20 giây." |
| 1.13 | Hộ | Mở hồ sơ, phần **Giấy tờ đã cấp**: mở Giấy chứng nhận | PDF có QR và dòng **"Bản mô phỏng phục vụ đồ án – không có giá trị pháp lý"** | |
| 1.14 | Hộ | Trang chủ hoặc thẻ **cấp độ** | **Cấp 3 – Đủ điều kiện thuê ô**. Còn thiếu: kiểm tra thực địa, niêm yết công khai | "Lên cấp 4 cần phường kiểm tra thực địa và niêm yết 7 ngày." |

**Kiểm tra phân quyền ngay trong kịch bản** (nên làm 1–2 ý để hội đồng thấy):

- Ở bước 1.6, mở hồ sơ bằng tài khoản **chuyên viên**: không có nút *Tiếp nhận*. Gọi thẳng API sẽ
  nhận 403.
- Ở bước 1.11, tài khoản **một cửa** và **chuyên viên** không có nút *Phê duyệt*.
- Đăng nhập `0900000001` (quản trị nền tảng): không vào được hộp duyệt của phường.

---

## 3. Kịch bản 2: hộ gia đình 3 thành viên, có biên bản họp

**Tài khoản:** hộ `0905109002` và ba cán bộ như kịch bản 1.

| # | Vai | Thao tác | Kết quả mong đợi |
| --- | --- | --- | --- |
| 2.1 | Hộ | Đăng ký mới. Ở bước chủ thể chọn **Các thành viên hộ gia đình**. Dòng đầu là chủ hộ (quét CCCD). **+ Thêm thành viên hộ gia đình** 2 lần: "Nguyễn Văn Bình – Chồng" và "Nguyễn Thị Cúc – Con", mỗi người một số định danh 12 số | Bảng có 3 người |
| 2.2 | Hộ | Bước giấy tờ: tải CCCD của từng thành viên, **chưa** tải biên bản, bấm **Nộp hồ sơ** | Bị chặn, báo **HKD-10** (thiếu biên bản họp hoặc văn bản ủy quyền) |
| 2.3 | Hộ | Tải **"Biên bản họp thành viên hộ gia đình"**, bấm **Nộp hồ sơ** | Đã nộp |
| 2.4 | Một cửa → Lãnh đạo → Chuyên viên | Tiếp nhận, phân công, xác nhận đối chiếu CCCD | |
| 2.5 | Chuyên viên | Mục kiểm tra ủy quyền: đánh dấu đủ chữ ký 3 thành viên và có công chứng/chứng thực, bấm **Ghi kết quả kiểm tra** | **"Đã ghi kết quả kiểm tra ủy quyền"**. Dòng thời gian có bước *ủy quyền* |
| 2.6 | Chuyên viên → Lãnh đạo | Ghi ý kiến, rồi **Phê duyệt** | Sau khoảng 20 giây: **Đã duyệt** |
| 2.7 | Kiểm tra | | Hồ sơ có 3 thành viên. Cả 3 số định danh bị khóa vào hộ này, không ai dùng lại được để lập hộ khác |

---

## 4. Kịch bản 3: bán rong miễn đăng ký (lối C)

**Tài khoản:** hộ `0905109003` và ba cán bộ.

| # | Vai | Thao tác | Kết quả mong đợi |
| --- | --- | --- | --- |
| 3.1 | Hộ | Chọn **"Bán hàng rong, không phải đăng ký"**, đánh dấu thu nhập thấp. Quét CCCD, ghi ngành hàng (vd "Gánh chè"), cam kết ATTP, **Nộp hồ sơ** | Đã nộp. Màn hình giải thích: *"Người bán rong… không phải đăng ký hộ kinh doanh; chỉ cần danh tính, ngành hàng và cam kết an toàn thực phẩm."* |
| 3.2 | Cán bộ | Tiếp nhận, phân công, đối chiếu CCCD, ghi ý kiến đồng ý | Chờ phê duyệt |
| 3.3 | Lãnh đạo | Thử **Ghi nhận lệ phí** | Bị từ chối: *"Hồ sơ này không thu lệ phí: … người bán hàng rong không phải đăng ký."* |
| 3.4 | Lãnh đạo | **Phê duyệt** | **Đã duyệt ngay**, không chờ mã số thuế |
| 3.5 | Hộ | Xem hồ sơ | **Không** có mã số hộ, **không** có tên "HỘ KINH DOANH …", **không** có Giấy chứng nhận. Thanh tiến trình kết thúc ở **"Không cấp mã số" → "Đã xác nhận"**; thẻ *Tiến trình* ghi Kết quả: *"Phường đã xác nhận người bán hàng rong…"* |

Lời thuyết minh: "Lối C dành cho người bán rong thu nhập thấp, không phải đăng ký hộ kinh doanh.
Phường chỉ xác nhận danh tính, ngành hàng và cam kết ATTP."

---

## 5. Kịch bản 4: bị yêu cầu bổ sung 2 lần rồi được duyệt

**Tài khoản:** hộ `0905109004` và ba cán bộ.

| # | Vai | Thao tác | Kết quả mong đợi |
| --- | --- | --- | --- |
| 4.1 | Hộ | Nộp một hồ sơ cá nhân bình thường (như 1.1–1.5) | Đã nộp |
| 4.2 | Một cửa | Chọn **Hồ sơ chưa đủ**: mục HKD-02, lý do "Ảnh CCCD mặt sau bị mờ". Bấm **Gửi yêu cầu bổ sung** | **"Đã yêu cầu bổ sung hồ sơ"**. Trạng thái **Cần bổ sung**. Có *Thông báo yêu cầu bổ sung* (PDF) số 1 |
| 4.3 | Hộ | Mở hồ sơ, thấy **"Phường chưa nhận hồ sơ. Bấm từng mục để sửa"**. Tải lại ảnh mặt sau, bấm **Cập nhật & Gửi lại** | **"Đã cập nhật và gửi lại hồ sơ"**. Trạng thái Đã nộp |
| 4.4 | Một cửa → Lãnh đạo | Tiếp nhận (đủ), phân công | |
| 4.5 | Chuyên viên | Chọn ý kiến **Yêu cầu bổ sung**: HKD-06, "Ghi rõ món bán". Bấm ghi ý kiến | Chờ phê duyệt |
| 4.6 | Lãnh đạo | Chọn **Yêu cầu bổ sung**, lý do "Ghi rõ ngành nghề" | Cần bổ sung. *Thông báo yêu cầu bổ sung* số 2 |
| 4.7 | Hộ | Sửa ngành nghề thành "Bán bánh căn, bánh xèo", bấm **Cập nhật & Gửi lại** | Đã nộp |
| 4.8 | Cán bộ | Tiếp nhận, phân công, đối chiếu CCCD, ý kiến đồng ý, **Phê duyệt** | Sau khoảng 20 giây: **Đã duyệt** |
| 4.9 | Kiểm tra | Dòng thời gian của hồ sơ | 2 lần yêu cầu bổ sung, cả 2 đã giải quyết, có 2 file thông báo PDF |

Lời thuyết minh: "Mỗi lần trả hồ sơ đều có thông báo bằng văn bản, liệt kê đúng mục cần sửa. Dân
chỉ sửa mục đó và gửi lại; phường thấy lịch sử đầy đủ."

---

## 6. Kịch bản 5: một người đứng tên hai hộ bị chặn (BR-06, HKD-03)

**Tài khoản:** hộ `0905000103` (Phường Thanh Khê), hoặc bất kỳ vendor nào chưa nộp hồ sơ.

Số định danh **`048185000001`** đang là chủ hộ của hồ sơ #1 (đã duyệt, vendor `0905000101`).

| # | Vai | Thao tác | Kết quả mong đợi |
| --- | --- | --- | --- |
| 5.1 | Hộ | Đăng ký mới, chọn **Các thành viên hộ gia đình**. Thêm một thành viên số định danh `048185000001`, quan hệ "Chị". Lưu hoặc tiếp tục | Bị chặn, báo **HKD-03**: *"Số định danh của chủ hộ hoặc của một thành viên hộ gia đình đã có trong một hồ sơ hộ kinh doanh khác còn hiệu lực. Mỗi cá nhân… chỉ được đăng ký 01 hộ kinh doanh trên phạm vi toàn quốc…"* |
| 5.2 | Kiểm tra | Danh sách hồ sơ của tài khoản | Không có hồ sơ nào được tạo |

Lời thuyết minh: "Theo Nghị định 168/2025, mỗi cá nhân, kể cả thành viên hộ gia đình, chỉ đăng ký
một hộ kinh doanh. Muốn bán thêm điểm thì thêm địa điểm kinh doanh cho hộ đã có."

> Đã chạy thật bước 5.1 qua API trên DB dựng từ script (11/12/2026): trả về 409 HKD-03, không tạo
> hồ sơ.

---

## 7. Bảng kiểm thử nhanh (tự đánh dấu khi diễn tập)

| # | Ca kiểm thử | Tài khoản | Mong đợi | Đạt? |
| --- | --- | --- | --- | --- |
| T1 | Đăng nhập từng vai | 4 tài khoản ở §0.2 | Vào đúng giao diện vai | ☐ |
| T2 | Chức năng cán bộ đúng | `0983000005` / `…04` / `…06` | Chỉ thấy nút của chức năng mình (tiếp nhận / thẩm định / phê duyệt) | ☐ |
| T3 | Cấp độ hộ 0–5 hiển thị đúng | `0905000108` (0), `0905000104` (1), `0905000101` (2), `0905000102` (3), `0905100001` (4), `0905100002` (5) | Thẻ cấp độ đúng số | ☐ |
| T4 | Kịch bản 1 | §2 | Đã duyệt, mã `SIM…`, PDF có dòng mô phỏng, cấp 3 | ☐ |
| T5 | Kịch bản 2 | §3 | HKD-10 khi thiếu biên bản, sau đó duyệt được | ☐ |
| T6 | Kịch bản 3 | §4 | Lệ phí bị từ chối, duyệt ngay, không giấy chứng nhận | ☐ |
| T7 | Kịch bản 4 | §5 | 2 lần bổ sung, 2 PDF thông báo, cuối cùng duyệt | ☐ |
| T8 | Kịch bản 5 | §6 | HKD-03, không tạo hồ sơ | ☐ |
| T9 | Chủ hộ chưa đủ 18 tuổi | Hộ chưa nộp, sửa ngày sinh thành năm 2010 | HKD-02, không nộp được | ☐ |
| T10 | Quản trị nền tảng vào việc của phường | `0900000001` | Bị từ chối (403) | ☐ |
| T11 | Hộ khác xem hồ sơ người khác | `0905000102` mở `/vendor/registrations/1` | Không xem được | ☐ |
| T12 | Selfie không bắt buộc | Bất kỳ hồ sơ nào | Nộp được khi không chụp selfie | ☐ |
| T13 | Xem số định danh đầy đủ | Chuyên viên đang xử lý hồ sơ | Xem được và có ghi nhật ký truy cập. Cán bộ khác không xem được | ☐ |
| T14 | Đã có hồ sơ còn hiệu lực thì không lập thêm | `0905109001` sau kịch bản 1 | Trang **Đăng ký kinh doanh** không còn nút *Đăng ký kinh doanh mới*, thay bằng **Mở hồ sơ #…** và dòng giải thích "chỉ được đăng ký 01 hộ kinh doanh". Gõ thẳng `/vendor/registrations/new/type` bị chuyển về danh sách | ☐ |
| T15 | Chọn ngành bằng từ đời thường | Bất kỳ hộ nào, bước chi tiết mục 3 | Bấm vào ô *Tên ngành*: hiện cả danh mục kèm dòng "VD: …". Gõ "tra da" ra **5630**; gõ mã `5610` tự điền tên ngành; mã `9999` báo *"Mã không có trong danh mục"*. Dòng ngành thêm sau cũng có gợi ý | ☐ |

---

## 8. Sự cố thường gặp và cách xử lý

| Sự cố | Cách xử lý |
| --- | --- |
| Tài khoản demo báo "đã có một hồ sơ còn hiệu lực" (HKD-03) | Đã dùng ở lần diễn tập trước. Chạy lại `./scripts/setup-local-db.ps1 -Recreate` |
| OCR không điền được gì | Ảnh mờ hoặc thiếu mạng. Gõ tay các trường; hồ sơ vẫn nộp được (chỉ cảnh báo) |
| Treo ở **Chờ mã số thuế** | Đợi thêm 20–35 giây rồi tải lại. Kiểm tra API còn chạy (worker thuế chạy trong API) |
| Trang báo lỗi 500 sau khi kéo code mới | DB cũ chưa có schema mới. Dựng lại DB bằng `-Recreate` |
| Lỡ đăng nhập nhầm vai | Dùng cửa sổ riêng cho mỗi vai (§0.2) |

---

## 9. Câu hỏi hội đồng hay hỏi và ý trả lời

- **Có xác minh danh tính thật không?** Không. OCR chỉ điền sẵn, người dân xác nhận, cán bộ đối
  chiếu bản chính rồi bấm "Xác nhận đã đối chiếu CCCD". Không kết nối VNeID hay CSDL dân cư.
- **Mã số hộ, giấy chứng nhận có giá trị không?** Không. Đều là bản mô phỏng (mã `SIM…`) và in dòng
  "không có giá trị pháp lý".
- **Sao cần 3 cán bộ?** Tách nhiệm vụ theo quy trình một cửa: tiếp nhận, thẩm định, phê duyệt.
  Mỗi chức năng được kiểm tra ở backend, không chỉ ẩn nút. Ma trận đầy đủ ở
  `registration-permission-matrix.md`.
- **Chống một người đứng tên nhiều hộ thế nào?** Mỗi số định danh (chủ hộ và thành viên) được khóa
  vào đúng một hồ sơ còn hiệu lực (`RegistrationIdentityClaims`). Hồ sơ thứ hai bị chặn HKD-03.
- **Dữ liệu cá nhân bảo vệ ra sao?** Số định danh hiển thị che bớt. Chỉ cán bộ đang xử lý mới xem
  đầy đủ, và mỗi lần xem đều ghi nhật ký. Ảnh CCCD mở qua link ký số hết hạn sau 5 phút.
  Người dùng quản lý các đồng ý xử lý dữ liệu của mình (theo Luật Bảo vệ dữ liệu cá nhân).
- **Kiểm thử thế nào?** 4.347 test backend pass. 5 kịch bản trên chạy tự động qua API thật, cùng
  ma trận phân quyền 8 vai × các endpoint mới. Xem `registration-test-results.md`.
