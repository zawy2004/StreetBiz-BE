---
title: Đặt món, thanh toán, nhận món, hoàn tiền và khiếu nại
roles: CUSTOMER, GUEST, VENDOR
version: 2026-12-06
---
## Trạng thái của một đơn hàng
Đơn mới tạo ở trạng thái Chờ thanh toán. Thanh toán thành công thì đơn thành Mới đặt và quầy mới thấy đơn; thanh toán thất bại hoặc hết thời gian thì đơn bị hủy. Quầy nhận đơn (Quầy đã nhận), chuẩn bị (Đang chuẩn bị) rồi báo Sẵn sàng để lấy. Khi khách nhận món, đơn thành Hoàn tất. StreetBiz là đặt trước và tự đến lấy tại quầy, không có giao hàng.

## Thanh toán đơn hàng
Tiền đơn hàng được chuyển thẳng vào tài khoản của quầy qua Chuyển khoản VietQR; mã QR dùng được khoảng 30 phút. Quầy chưa kết nối tài khoản nhận tiền thì chưa nhận đơn trực tuyến. Ví MoMo và ZaloPay chỉ xuất hiện khi được cấu hình và đang được ghi rõ là Thử nghiệm. Đơn chỉ được tính là đã thanh toán khi hệ thống nhận xác nhận từ cổng thanh toán; ảnh chụp chuyển khoản không thay thế được xác nhận này.

## Hủy đơn và bị từ chối
Khách có thể hủy đơn khi đang Chờ thanh toán, hoặc khi đơn đã thanh toán nhưng quầy chưa nhận (Mới đặt). Quầy có thể từ chối đơn Mới đặt. Đơn đã thanh toán mà bị hủy hoặc bị từ chối sẽ phát sinh yêu cầu hoàn tiền.

## Hoàn tiền đơn trả bằng chuyển khoản
Vì tiền nằm trong tài khoản của quầy, quầy tự chuyển khoản hoàn lại và ghi nhận trên StreetBiz kèm mã giao dịch ngân hàng, hạn là 3 ngày. Khách xem trạng thái hoàn tiền trong đơn và xác nhận Đã nhận hoặc Chưa nhận trong 7 ngày; chọn Chưa nhận thì yêu cầu được mở lại và quầy được báo. Quầy để quá hạn hoàn tiền sẽ bị tạm dừng nhận thanh toán trực tuyến cho đến khi ghi nhận đã hoàn.

## Thời gian chờ và báo "Tôi đang đến"
Màn hình theo dõi đơn ước tính khi nào món sẵn sàng dựa trên thời gian chuẩn bị thực tế của quầy trong 30 ngày gần nhất; quầy chưa đủ dữ liệu thì dùng mức mặc định 10–20 phút. Khi đơn chưa được lấy, khách có thể bấm "Tôi đang đến" để báo quầy; mỗi đơn báo được tối đa 3 lần, bấm lại trong 2 phút không gửi thêm. Quầy bấm "Đã thấy" để khách biết quầy đã nhận tin.

## Đánh giá và khiếu nại
Đơn Hoàn tất có thể được đánh giá từ 1 đến 5 sao kèm nhận xét, mở từ mục Đơn hàng. Khiếu nại chỉ gửi được cho đơn đã thanh toán; chọn loại Khiếu nại hoặc Yêu cầu hoàn tiền, mô tả vấn đề và số tiền muốn hoàn (không vượt quá số đã trả trừ phần đã hoàn). Mỗi đơn chỉ có một khiếu nại đang mở. Quản trị nền tảng xử lý khiếu nại và khách xem kết quả trong đơn. Khiếu nại đơn hàng khác với phản ánh vi phạm vỉa hè, vốn gửi từ hồ sơ công khai của người bán.
