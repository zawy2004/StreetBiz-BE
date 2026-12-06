<!-- Không được nạp vào trợ lý: file này chỉ hướng dẫn cách viết tài liệu. -->
# Kho tài liệu của Trợ lý StreetBiz (RAG)

Mỗi file `.md` khác README trong thư mục này là một tài liệu đã duyệt mà trợ lý được phép tra cứu.
Trợ lý chia tài liệu theo từng mục `##`, tạo vector (embedding) cho mỗi mục và tìm mục gần nghĩa nhất với câu hỏi.

Quy tắc:
- Đầu file có khối thông tin: `title`, `roles` (GUEST, CUSTOMER, VENDOR, WARD_AUTHORITY, PLATFORM_ADMIN; để trống = mọi vai trò), `version`.
- Chỉ viết điều hệ thống thật sự làm, đúng tên màn hình thật. Không ghi dữ liệu cá nhân, khóa bí mật hay đường dẫn mã nguồn.
- Mỗi mục `##` nên dài 60–400 từ và tự đủ nghĩa (trợ lý có thể chỉ đọc một mục).
- Sửa tài liệu xong: build lại API; mục đổi nội dung sẽ được tạo vector lại, mục không đổi dùng lại vector cũ.
