using DocumentFormat.OpenXml.Packaging;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Services.Documents;
using static StreetBiz.Infrastructure.Tests.Support.SqliteTestDatabase;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>SIDE-05: the printed rental contract, filled from the ward's and the household's records.</summary>
public sealed class RentalContractDocumentTests
{
    private static async Task SeedDetailsAsync(Support.SqliteTestDatabase f)
    {
        var ward = await f.Db.AdministrativeUnits.SingleAsync(u => u.unit_id == Ward);
        ward.contact_phone = "02363888888";
        // Fines go to the Treasury; the rent goes to the ward's own fee account, which the contract prints.
        ward.treasury_account_number = "7111";
        ward.treasury_account_name = "KHO BAC NHA NUOC KHU VUC XII";
        f.Db.PayeeAccounts.Add(new PayeeAccount
        {
            owner_type = "WARD", ward_unit_id = Ward, client_id = "c", api_key_protected = "k", checksum_key_protected = "s",
            webhook_token = "w", created_by = Officer, account_number = "0041000123456", account_name = "UBND PHUONG MOT",
            bank_name = "Vietcombank Đà Nẵng",
        });
        var contract = await f.Db.RentalContracts.SingleAsync(c => c.contract_id == ContractA);
        contract.revocation_threshold_count = 3;
        contract.revocation_threshold_days = 365;

        var officer = await f.Db.UserAccounts.SingleAsync(u => u.user_id == Officer);
        officer.full_name = "Lê Văn Duyệt";
        officer.sanction_authority_title = "Phó Chủ tịch UBND phường";
        var owner = await f.Db.UserAccounts.SingleAsync(u => u.user_id == VendorA);
        owner.full_name = "Trần Thị Ba";

        var registration = await f.Db.BusinessRegistrations.SingleAsync(r => r.registration_id == RegistrationA);
        registration.owner_date_of_birth = new DateOnly(1985, 4, 12);
        registration.owner_gender = "FEMALE";
        registration.id_number = "048185000123";
        registration.id_issued_date = new DateOnly(2021, 6, 1);
        registration.id_issued_place = "Cục Cảnh sát QLHC về TTXH";
        registration.permanent_address = "12 Lê Duẩn, Hải Châu, Đà Nẵng";
        registration.business_line = "bánh mì, nước giải khát";

        var application = await f.Db.RentalApplications.SingleAsync(a => a.application_id == ApplicationA);
        application.reviewed_by = Officer;
        application.reviewer_role = "WARD_AUTHORITY";
        application.commitments_accepted_at = new DateTime(2026, 8, 30, 2, 15, 0, DateTimeKind.Utc);

        var zone = await f.Db.PricingZones.SingleAsync(z => z.zone_id == Zone);
        zone.zone_code = "NVL";
        zone.price_per_month = 900_000m;
        zone.rental_mode = RentalModes.Standard;
        zone.regulation_ref = "Quyết định số 12/QĐ-UBND về quản lý vỉa hè";
        zone.available_from = new TimeOnly(6, 0);
        zone.available_to = new TimeOnly(22, 0);
        f.Db.ZoneFeeComponents.Add(new ZoneFeeComponent
        {
            zone_id = Zone, component_name = "Phí vệ sinh", calc_basis = FeeBases.PerTerm, unit_amount = 50_000m, sort_order = 1,
        });

        var generated = new DateTime(2026, 9, 1, 1, 0, 0, DateTimeKind.Utc);
        f.Db.FeeSchedules.AddRange(
            new FeeSchedule { fee_schedule_id = 1, contract_id = ContractA, revision = 1, total_amount = 1m, generated_at = generated, superseded_at = generated },
            new FeeSchedule { fee_schedule_id = 2, contract_id = ContractA, revision = 2, total_amount = 3_250_000m, generated_at = generated });
        await f.Db.SaveChangesAsync();
        f.Db.FeeScheduleItems.AddRange(
            new FeeScheduleItem { fee_schedule_id = 1, due_date = new DateOnly(2026, 9, 1), amount = 1m, item_status = "UNPAID" },
            new FeeScheduleItem { fee_schedule_id = 2, due_date = new DateOnly(2026, 9, 1), amount = 1_450_000m, deposit_amount = 500_000m, item_status = "PAID" },
            new FeeScheduleItem { fee_schedule_id = 2, due_date = new DateOnly(2026, 10, 1), amount = 900_000m, item_status = "UNPAID" },
            new FeeScheduleItem { fee_schedule_id = 2, due_date = new DateOnly(2026, 10, 31), amount = 900_000m, item_status = "UNPAID" });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task The_document_data_comes_from_the_ward_the_household_the_slot_and_the_current_schedule()
    {
        using var f = await CreateAsync();
        await SeedDetailsAsync(f);

        var d = await new RentalContractRepository(f.Db).GetDocumentDataAsync(ContractA, default);

        Assert.NotNull(d);
        Assert.Equal(VendorA, d!.VendorId);
        Assert.Equal(92, d.TermDays); // 01/09 to 01/12, both days counted
        Assert.Equal(("Phường Một", "Lê Văn Duyệt", "Phó Chủ tịch UBND phường", "0041000123456"),
            (d.Lessor.WardName, d.Lessor.RepresentativeName, d.Lessor.RepresentativeTitle, d.Lessor.AccountNumber));
        Assert.Equal(("Quán A", "Trần Thị Ba", "048185000123", "09000000" + VendorA.ToString("00")),
            (d.Lessee.BusinessName, d.Lessee.OwnerFullName, d.Lessee.IdNumber, d.Lessee.Phone));
        Assert.Equal(("S-01", "NVL", 2m, 3m), (d.Slot.SlotCode, d.Slot.ZoneCode, d.Slot.WidthMeters, d.Slot.LengthMeters));
        Assert.Equal(900_000m, d.Pricing.MonthlyPrice);
        Assert.Single(d.Components);
        // Only the current revision, oldest first.
        Assert.Equal(new[] { 1_450_000m, 900_000m, 900_000m }, d.Instalments.Select(i => i.Amount));
        Assert.Equal(500_000m, d.Instalments.Sum(i => i.DepositAmount));
        Assert.Null(await new RentalContractRepository(f.Db).GetDocumentDataAsync(999, default));
    }

    [Fact]
    public async Task The_docx_reads_as_the_slot_rental_contract_with_the_records_filled_in()
    {
        using var f = await CreateAsync();
        await SeedDetailsAsync(f);
        var d = (await new RentalContractRepository(f.Db).GetDocumentDataAsync(ContractA, default))!;

        var bytes = new RentalContractDocumentGenerator().BuildDocx(d, new DateTime(2026, 12, 8, 3, 0, 0, DateTimeKind.Utc));

        using var stream = new MemoryStream(bytes);
        using var word = WordprocessingDocument.Open(stream, false);
        var text = word.MainDocumentPart!.Document!.Body!.InnerText;
        string[] inOrder =
        [
            "CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM", "HỢP ĐỒNG THUÊ Ô KINH DOANH TRÊN VỈA HÈ", "Số: 1/HĐ-TVH",
            "Căn cứ Điều 21 Nghị định số 165/2024/NĐ-CP", "Căn cứ Quyết định số 12/QĐ-UBND về quản lý vỉa hè;",
            "1. Bên cho thuê (Bên A): ỦY BAN NHÂN DÂN PHƯỜNG MỘT", "Đại diện: Ông/bà Lê Văn Duyệt", "Chức vụ: Phó Chủ tịch UBND phường",
            "Tài khoản chuyên thu phí số: 0041000123456", "Tại: Vietcombank Đà Nẵng",
            "2. Bên thuê (Bên B): HỘ KINH DOANH QUÁN A", "Đại diện (chủ hộ): Ông/bà Trần Thị Ba", "Sinh ngày: 12/04/1985",
            "Giới tính: Nữ", "Số định danh cá nhân/CCCD: 048185000123", "Cấp ngày: 01/06/2021",
            "Nơi đăng ký thường trú: 12 Lê Duẩn, Hải Châu, Đà Nẵng",
            "Điều 1. Ô kinh doanh cho thuê", "Mã ô: S-01; thuộc khu/tuyến: Nguyễn Văn Linh (NVL).",
            "Kích thước: dài 3 m x rộng 2 m (diện tích 6 m²).", "từ 06:00 đến 22:00 hằng ngày",
            "Mục đích sử dụng: kinh doanh bánh mì, nước giải khát",
            "Điều 2. Thời hạn thuê", "92 ngày, từ ngày 01/09/2026 đến hết ngày 01/12/2026",
            "Điều 3. Giá thuê, tiền đặt cọc và phương thức thanh toán", "Giá thuê: 900.000 đồng/tháng.",
            "Phí vệ sinh", "Mỗi kỳ hợp đồng",
            "Tổng số tiền Bên B phải nộp theo hợp đồng: 3.250.000 đồng, trong đó tiền đặt cọc: 500.000 đồng.",
            "01/09/2026", "1.450.000", "01/10/2026", "31/10/2026",
            "tài khoản chuyên thu phí đứng tên Bên A", "không nộp vào tài khoản cá nhân",
            "Tiền đặt cọc chỉ thu một lần ở hợp đồng đầu tiên",
            "Điều 4. Quyền và nghĩa vụ của Bên A", "1. Bên A có các quyền sau:", "2. Bên A có các nghĩa vụ sau:",
            "Điều 5. Quyền và nghĩa vụ của Bên B", "lúc 09:15 ngày 30/08/2026", "đ) Trực tiếp kinh doanh tại ô",
            "Điều 6. Vi phạm hợp đồng và xử lý vi phạm", "Bên A không tính lãi và không phạt tiền đối với việc chậm nộp.",
            "Quá 30 ngày kể từ hạn nộp", "Quá 60 ngày kể từ hạn nộp",
            "có từ 03 quyết định xử phạt vi phạm hành chính đã có hiệu lực về các hành vi tại khoản này trong 365 ngày",
            "bảng quyết toán tiền dự kiến", "02 ngày làm việc nếu giải trình trực tiếp", "không kèm tiền phạt",
            "Bên B không bị mất tiền đặt cọc.", "8. Trách nhiệm của Bên A khi vi phạm hợp đồng:",
            "mức trung bình của khung", "chỉ bị xử phạt một lần",
            "Điều 7. Chấm dứt hợp đồng và bàn giao lại ô", "5. Quyết định thu hồi ô bị hủy",
            "Điều 8. Sự kiện bất khả kháng", "Điều 9. Thông báo giữa hai bên",
            "Điều 10. Khiếu nại và giải quyết tranh chấp", "trong thời hạn 90 ngày kể từ ngày nhận quyết định", "Lệnh hoàn trả", "Điều 11. Điều khoản chung",
            "ĐẠI DIỆN BÊN B", "Trần Thị Ba", "ĐẠI DIỆN BÊN A", "Lê Văn Duyệt",
            "Bản in từ hệ thống StreetBiz lúc 10:00 ngày 08/12/2026. Tình trạng hợp đồng: đang hiệu lực.",
        ];
        var at = 0;
        foreach (var item in inOrder)
        {
            var next = text.IndexOf(item, at, StringComparison.Ordinal);
            Assert.True(next >= 0, $"Missing or out of order: {item}");
            at = next + item.Length;
        }
    }

    [Theory]
    [InlineData("Phường Hải Châu", "Ủy ban nhân dân phường Hải Châu")]
    [InlineData("UBND Phường Thạc Gián", "UBND Phường Thạc Gián")]
    [InlineData("Xã Hòa Vang", "Ủy ban nhân dân Xã Hòa Vang")]
    public void The_lessor_is_the_wards_peoples_committee(string ward, string expected) =>
        Assert.Equal(expected, RentalContractDocumentGenerator.WardAuthority(ward));

    [Fact]
    public async Task Details_not_on_record_print_as_blanks_and_a_contract_without_a_schedule_says_so()
    {
        using var f = await CreateAsync();
        var d = (await new RentalContractRepository(f.Db).GetDocumentDataAsync(ContractA, default))!;

        var bytes = new RentalContractDocumentGenerator().BuildDocx(d, DateTime.UtcNow);

        using var stream = new MemoryStream(bytes);
        using var word = WordprocessingDocument.Open(stream, false);
        var text = word.MainDocumentPart!.Document!.Body!.InnerText;
        Assert.Contains("Sinh ngày: ..../..../........", text);
        Assert.Contains("Tổng số tiền và lịch nộp tiền được Bên A lập khi hợp đồng có hiệu lực", text);
        Assert.Contains("Giá thuê: 900.000 đồng/tháng.", text); // 30.000 đồng/ngày x 30
        Assert.DoesNotContain("Căn cứ Quyết định", text);
    }
}
