# Email giao dịch (transactional email)

StreetBiz gửi email cho hộ kinh doanh ở 3 thời điểm. Đây là câu trả lời cho câu hỏi "hộ biết kết quả bằng cách nào?":

| Khi nào | Mẫu | Nguồn |
| --- | --- | --- |
| Phường duyệt / từ chối / yêu cầu bổ sung **hồ sơ đăng ký kinh doanh** | `02-case-decision.html` | thông báo `ENROLLMENT_STATUS_UPDATE` |
| Phường cấp phép / từ chối **đơn thuê ô vỉa hè** | `02-case-decision.html` | `PERMIT_ISSUED`, `PERMIT_APPLICATION_REJECTED` |
| Thanh toán **phí thuê ô** hoặc **tiền phạt** thành công (biên lai) | `03-payment-receipt.html` | `FEE` / `PENALTY` có hoá đơn phát hành cùng lúc |
| **Giấy phép sắp hết hạn** (còn 30 ngày, rồi còn 7 ngày) | `04-permit-expiring.html` | `PERMIT_EXPIRING` do `PermitExpiryReminderSweeper` tạo |
| Xác thực địa chỉ email | `01-email-verification.html` | `POST /api/account/email/code` |

Đăng nhập vẫn bằng số điện thoại. Email là tuỳ chọn và **chỉ được lưu sau khi chủ tài khoản nhập đúng mã 6 số gửi tới địa chỉ đó**. Nhờ vậy, kết quả hồ sơ và biên lai không bao giờ bị gửi tới một địa chỉ chưa được chứng minh là của họ. Chủ tài khoản có thể tắt nhận email; thông báo trong ứng dụng vẫn giữ nguyên.

## Cách hoạt động

```
Nghiệp vụ (duyệt hồ sơ, thanh toán, bộ nhắc hết hạn)
   │  ghi một dòng Notifications như trước, không gọi email
   ▼
NotificationPushInterceptor  (chỉ chạy SAU KHI giao dịch DB commit; rollback thì không gửi gì)
   ├─► PushQueue                 → điện thoại (Expo)
   └─► NotificationEmailQueue    → lọc các loại ở bảng trên
          ▼
NotificationEmailDispatcher (BackgroundService, không chặn request)
   1. NotificationEmailComposer đọc hồ sơ / hợp đồng / hoá đơn liên quan
      và bỏ qua nếu người nhận chưa xác thực email hoặc đã tắt email
   2. SmtpEmailService (MailKit) render mẫu rồi gửi; thử lại 2 lần (5 s, 30 s)
```

- **Mẫu** nằm ở `src/StreetBiz.Infrastructure/Email/Templates/*.html` và được nhúng vào DLL (embedded resource), nên không thể thiếu file khi publish Docker. Các biến dạng `{{tenBien}}` được **mã hoá HTML** trước khi chèn: tên quán hay lý do do người khác gõ không thể chèn thẻ vào mail. Tiêu đề mail là chữ thuần, không mã hoá.
- **Thêm một loại mail:** thêm giá trị vào `EmailTemplate`, thêm một dòng vào `EmailTemplateCatalog.Map`, tạo file `.html`, rồi soạn biến trong `NotificationEmailComposer`.
- **Biên lai và nhắc phí** đều là thông báo loại `FEE`. Mail chỉ được gửi khi có hoá đơn phát hành **cùng thời điểm** với thông báo, nên lời nhắc đóng phí không bị gửi nhầm thành biên lai.
- **Log** không ghi địa chỉ email hay nội dung, chỉ ghi tên mẫu. Riêng Development khi email đang tắt thì ghi `[DEV-EMAIL]` kèm các giá trị, gồm cả mã xác thực, giống `[DEV-SMS]`.

## Bật gửi mail

Mặc định `Email:Enabled=false`: không gửi gì ra ngoài.

1. Dùng một tài khoản Gmail riêng cho StreetBiz. Bật **Xác minh 2 bước**, vào https://myaccount.google.com/apppasswords và tạo App Password (16 ký tự).
2. **Máy dev:**
   ```bash
   dotnet user-secrets --project src/StreetBiz.API set Email:Enabled true
   dotnet user-secrets --project src/StreetBiz.API set Email:Username ten@gmail.com
   dotnet user-secrets --project src/StreetBiz.API set Email:Password "abcd efgh ijkl mnop"
   dotnet user-secrets --project src/StreetBiz.API set Email:FrontendBaseUrl http://localhost:5173
   ```
3. **VPS:** thêm vào `/opt/streetbiz/api.env` (xem `deploy/vps/api.env.example`), rồi khởi động lại container API:
   ```
   Email__Enabled=true
   Email__Username=ten@gmail.com
   Email__Password=<App Password>
   ```
4. Logo trong mail lấy từ `Email:LogoUrl`, mặc định là `https://www.streetbiz.id.vn/email/streetbiz-mark.png`. File này nằm trong StreetBiz-FE `public/email/`, nên web phải được deploy trước thì logo mới hiện.

Gmail miễn phí gửi được khoảng 500 mail/ngày, đủ cho giai đoạn thí điểm. Nếu cần nhiều hơn, đổi sang SMTP của Brevo, SendGrid hay Amazon SES: chỉ cần đổi `Host`/`Port`/`Username`/`Password`, không phải sửa code.

## API (cần đăng nhập)

| Phương thức | Đường dẫn | Việc |
| --- | --- | --- |
| GET | `/api/account/email` | `{ email, verified, pendingEmail, codeExpiresAtUtc, notificationsEnabled }` |
| POST | `/api/account/email/code` | `{ email }`: gửi mã. Phải cách 60 giây giữa hai lần, tối đa 5 mã/giờ (429 kèm `retryAfterSeconds`). |
| POST | `/api/account/email/verify` | `{ code }`: mã sống 10 phút; nhập sai 5 lần thì phải xin mã mới |
| PUT | `/api/account/email/notifications` | `{ enabled }` |
| DELETE | `/api/account/email` | gỡ địa chỉ |

## Cơ sở dữ liệu đang chạy (dev dùng chung, VPS)

Bản sửa đổi này thêm 3 cột vào `UserAccounts` và bảng `EmailVerifications`. Hãy **backup trước**, rồi chạy các lệnh sau (chạy lại nhiều lần vẫn an toàn):

```sql
IF COL_LENGTH('dbo.UserAccounts', 'email') IS NULL
    ALTER TABLE dbo.UserAccounts ADD email NVARCHAR(254) NULL;
IF COL_LENGTH('dbo.UserAccounts', 'email_verified_at') IS NULL
    ALTER TABLE dbo.UserAccounts ADD email_verified_at DATETIME2 NULL;
IF COL_LENGTH('dbo.UserAccounts', 'email_notifications_enabled') IS NULL
    ALTER TABLE dbo.UserAccounts ADD email_notifications_enabled BIT NOT NULL
        CONSTRAINT DF_UserAccounts_EmailNotificationsEnabled DEFAULT 1;
GO
IF OBJECT_ID(N'dbo.EmailVerifications', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.EmailVerifications (
        verification_id BIGINT IDENTITY(1,1)  PRIMARY KEY,
        user_id         BIGINT                NOT NULL,
        email           NVARCHAR(254)         NOT NULL,
        code_hash       VARBINARY(32)         NOT NULL,
        attempt_count   TINYINT               NOT NULL DEFAULT 0,
        max_attempts    TINYINT               NOT NULL DEFAULT 5,
        expires_at      DATETIME2             NOT NULL,
        consumed_at     DATETIME2             NULL,
        created_at      DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT CK_EmailVerifications_Attempts CHECK (attempt_count <= max_attempts),
        CONSTRAINT FK_EmailVerifications_User FOREIGN KEY (user_id) REFERENCES dbo.UserAccounts(user_id)
    );
    CREATE INDEX IX_EmailVerifications_User ON dbo.EmailVerifications(user_id, created_at);
END
```

Nếu API chạy bằng login riêng (`streetbiz_app`), quyền trên schema `dbo` đã bao gồm cả bảng mới, không phải cấp thêm.
