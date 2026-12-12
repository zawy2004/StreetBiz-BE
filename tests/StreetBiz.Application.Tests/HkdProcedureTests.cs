using StreetBiz.Application.Common.Models;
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

    [Fact]
    public void Reception_numbers_carry_the_ward_code_the_day_and_a_four_digit_sequence()
    {
        HkdProcedure.ReceiptNumber(1, new DateOnly(2026, 12, 11), 1).Should().Be("00001-261211-0001");
        HkdProcedure.ReceiptNumber(20194, new DateOnly(2027, 1, 4), 37).Should().Be("20194-270104-0037");
    }

    [Theory]
    // Friday: Monday, Tuesday, Wednesday.
    [InlineData("2026-12-11", 3, "2026-12-16")]
    // Saturday counts from Monday.
    [InlineData("2026-12-12", 3, "2026-12-16")]
    // Over New Year's Day (Friday 01/01/2027).
    [InlineData("2026-12-30", 3, "2027-01-05")]
    [InlineData("2026-12-11", 1, "2026-12-14")]
    public void The_due_day_skips_weekends_and_public_holidays(string received, int days, string due) =>
        HkdProcedure.DueDate(DateOnly.Parse(received), days).Should().Be(DateOnly.Parse(due));

    [Fact]
    public void Days_off_stored_by_the_admin_move_the_due_day_and_the_days_left()
    {
        // A far-off week no other test uses: the calendar is process-wide.
        var monday = new DateOnly(2031, 3, 3);
        try
        {
            HkdProcedure.DueDate(monday.AddDays(-3), 3).Should().Be(new DateOnly(2031, 3, 5));
            BusinessCalendar.UseStoredDays([monday], [monday.AddDays(5)]);
            // Friday 28/02 + 3: Tuesday, Wednesday, Thursday (Monday is off).
            HkdProcedure.DueDate(monday.AddDays(-3), 3).Should().Be(new DateOnly(2031, 3, 6));
            // Saturday 08/03 is worked in exchange.
            HkdProcedure.DueDate(new DateOnly(2031, 3, 7), 1).Should().Be(new DateOnly(2031, 3, 8));
        }
        finally
        {
            BusinessCalendar.UseStoredDays([], []);
        }
    }

    [Theory]
    [InlineData("2026-12-11", "2026-12-16", 3)]
    [InlineData("2026-12-16", "2026-12-16", 0)]
    [InlineData("2026-12-15", "2026-12-16", 1)]
    // Overdue since Wednesday; Thursday and Friday passed, then the weekend.
    [InlineData("2026-12-19", "2026-12-16", -2)]
    public void Working_days_left_count_down_to_the_due_day_and_below_zero_once_overdue(string today, string due, int left) =>
        HkdProcedure.WorkingDaysLeft(DateOnly.Parse(today), DateOnly.Parse(due)).Should().Be(left);

    [Theory]
    [InlineData("RECEIVED", "2026-12-09", "2026-12-10", true)]
    [InlineData("RECEIVED", "2026-12-10", "2026-12-10", false)]
    public void A_received_file_is_overdue_like_one_under_review(string status, string due, string today, bool overdue) =>
        HkdProcedure.IsOverdue(status, DateOnly.Parse(due), DateOnly.Parse(today)).Should().Be(overdue);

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
