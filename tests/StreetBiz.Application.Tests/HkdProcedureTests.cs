using FluentAssertions;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.WardCompliance;

namespace StreetBiz.Application.Tests;

/// <summary>The household business registration procedure at the commune office.</summary>
public sealed class HkdProcedureTests
{
    [Fact]
    public void The_result_is_due_three_working_days_after_the_day_of_receipt()
    {
        // Received Friday 04/12/2026 at 16:00 Vietnam time: Monday, Tuesday, Wednesday.
        HkdProcedure.ResultDueOn(new DateTime(2026, 12, 4, 9, 0, 0, DateTimeKind.Utc)).Should().Be(new DateOnly(2026, 12, 9));
        // 23:30 Vietnam time on Monday is still Monday.
        HkdProcedure.ResultDueOn(new DateTime(2026, 12, 7, 16, 30, 0, DateTimeKind.Utc)).Should().Be(new DateOnly(2026, 12, 10));
    }

    [Theory]
    [InlineData("SUBMITTED", "2026-12-09", "2026-12-10", true)]
    [InlineData("UNDER_REVIEW", "2026-12-09", "2026-12-10", true)]
    [InlineData("SUBMITTED", "2026-12-10", "2026-12-10", false)]
    [InlineData("MORE_INFORMATION_REQUIRED", "2026-12-01", "2026-12-10", false)]
    [InlineData("APPROVED", "2026-12-01", "2026-12-10", false)]
    public void A_file_is_overdue_only_while_the_office_owes_the_result(string status, string due, string today, bool overdue) =>
        HkdProcedure.IsOverdue(status, DateOnly.Parse(due), DateOnly.Parse(today)).Should().Be(overdue);

    [Fact]
    public void Receipts_number_each_filing_and_certificates_are_unique_per_registration()
    {
        HkdProcedure.ReceiptNumber(12, 2).Should().Be("12.2/TNHS");
        HkdProcedure.CertificateNumber(10, 42).Should().Be("HKD-10-000042");
    }

    [Theory]
    [InlineData("Bánh mì Cô Ba", "bánh mì cô ba")]
    [InlineData("Hộ kinh doanh   Bánh mì  Cô Ba", "bánh mì cô ba")]
    [InlineData("HKD Bánh mì Cô Ba", "bánh mì cô ba")]
    public void Names_compare_without_the_prefix_case_or_spacing(string name, string key) =>
        HkdProcedure.NameKey(name).Should().Be(key);

    [Fact]
    public void Diacritics_make_a_different_name() =>
        HkdProcedure.NameKey("Bà Ba").Should().NotBe(HkdProcedure.NameKey("Ba Ba"));

    [Theory]
    [InlineData("Buôn bán MA TÚY", "Kinh doanh chất ma túy")]
    [InlineData("ban phao no", "Kinh doanh pháo nổ")]
    [InlineData("Dịch vụ đòi nợ thuê", "Kinh doanh dịch vụ đòi nợ")]
    [InlineData("Bán ngà voi, sừng tê giác", "Kinh doanh mẫu vật động vật, thực vật hoang dã bị cấm")]
    public void Banned_business_lines_are_caught_with_or_without_accents(string line, string label) =>
        HkdProcedure.BannedLine(line).Should().Be(label);

    [Theory]
    [InlineData("Bán bánh mì, nước giải khát")]
    [InlineData("Bán đôi nón lá")]
    [InlineData("Pháo hoa giấy trang trí")]
    [InlineData(null)]
    public void Ordinary_business_lines_pass(string? line) => HkdProcedure.BannedLine(line).Should().BeNull();

    [Fact]
    public void A_paid_fee_needs_its_amount_and_receipt_but_an_exempt_one_takes_neither()
    {
        var validator = new RecordEnrollmentFeeCommandValidator();
        validator.Validate(new RecordEnrollmentFeeCommand(2, new(false, 100_000m, "BL-1"))).IsValid.Should().BeTrue();
        validator.Validate(new RecordEnrollmentFeeCommand(2, new(false, null, "BL-1"))).IsValid.Should().BeFalse();
        validator.Validate(new RecordEnrollmentFeeCommand(2, new(false, 100_000m, ""))).IsValid.Should().BeFalse();
        validator.Validate(new RecordEnrollmentFeeCommand(2, new(true, null, null))).IsValid.Should().BeTrue();
        validator.Validate(new RecordEnrollmentFeeCommand(2, new(true, 50_000m, null))).IsValid.Should().BeFalse();
    }
}
