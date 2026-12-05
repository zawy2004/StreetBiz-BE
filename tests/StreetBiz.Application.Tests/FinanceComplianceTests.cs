using FluentAssertions;
using Moq;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.OrderRefunds;
using StreetBiz.Application.Features.PenaltyReceipts;
using StreetBiz.Application.Features.WardFinance;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Tests;

/// <summary>
/// Fine payment terms (due date, 0,05% a day late), the ward's Treasury account and statements, the
/// reduction or waiver of a fine, and the refunds a household makes by hand.
/// </summary>
public sealed class FinanceComplianceTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 3, 0, 0, DateTimeKind.Utc);

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }

    // --------------------------------------------------------------------- payment terms

    [Fact]
    public void A_fine_is_due_ten_days_after_the_decision_or_later_never_sooner()
    {
        var decided = new DateOnly(2026, 12, 1);

        PenaltyPaymentTerms.DueDate(decided, null).Should().Be(new DateOnly(2026, 12, 11));
        PenaltyPaymentTerms.DueDate(decided, 5).Should().Be(new DateOnly(2026, 12, 11));
        PenaltyPaymentTerms.DueDate(decided, 30).Should().Be(new DateOnly(2026, 12, 31));
    }

    [Fact]
    public void Each_day_late_adds_five_hundredths_of_a_percent()
    {
        var due = new DateOnly(2026, 12, 11);

        PenaltyPaymentTerms.Late(500_000m, due, due).Should().Be(new LatePayment(0, 0m));
        PenaltyPaymentTerms.Late(500_000m, due, due.AddDays(4)).Should().Be(new LatePayment(4, 1_000m));
        PenaltyPaymentTerms.Late(2_500_000m, due, due.AddDays(30)).Should().Be(new LatePayment(30, 37_500m));
        PenaltyPaymentTerms.Late(500_000m, null, due.AddDays(30)).Should().Be(new LatePayment(0, 0m));
    }

    [Fact]
    public void The_transfer_content_names_the_decision_without_accents()
    {
        PenaltyPaymentTerms.TransferContent("12/QĐ-XPHC", "Nguyễn Thị Đào")
            .Should().Be("NOP PHAT QD 12/QD-XPHC NGUYEN THI DAO");
    }

    [Fact]
    public void The_instructions_name_the_Treasury_account_and_the_due_date()
    {
        var lines = TreasuryPaymentGuide.Instructions(
            "12/QĐ-XPHC", new TreasuryAccount("7111", "KBNN khu vực XIII", "BIDV"), new DateOnly(2026, 12, 11));

        lines[0].Should().Contain("12/QĐ-XPHC").And.Contain("7111").And.Contain("BIDV");
        lines[2].Should().Contain("11/12/2026").And.Contain("0,05%");
    }

    [Fact]
    public async Task A_late_unpaid_fine_shows_what_is_owed_for_the_delay()
    {
        var vendor = new Mock<IVendorContext>();
        vendor.Setup(x => x.RequireVendorIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(4);
        var receipts = new Mock<IPenaltyReceiptRepository>();
        receipts.Setup(x => x.GetTreasuryAsync(4, 8, It.IsAny<CancellationToken>())).ReturnsAsync(new PenaltyTreasuryRow(
            8, 500_000m, "12/QĐ-XPHC", "Cản trở lối đi bộ", "S-01", "Phường Hải Châu", "UNPAID", Now.AddDays(-20), null,
            DueDate: new DateOnly(2026, 11, 30), Treasury: new TreasuryAccount("7111", "KBNN", null), PayerName: "Lan"));

        var dto = await new GetPenaltyTreasuryQueryHandler(vendor.Object, receipts.Object, new FixedClock(Now))
            .Handle(new GetPenaltyTreasuryQuery(8), default);

        dto.DueDate.Should().Be(new DateOnly(2026, 11, 30));
        dto.DaysLate.Should().Be(4);
        dto.LateAmount.Should().Be(1_000m);
        dto.TreasuryAccount!.AccountNumber.Should().Be("7111");
        dto.TransferContent.Should().Be("NOP PHAT QD 12/QD-XPHC LAN");
    }

    // ------------------------------------------------------------------- Treasury account

    private static IWardActorContext Ward(string? authority)
    {
        var context = new Mock<IWardActorContext>();
        context.Setup(x => x.RequireAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WardActor(3, 10, "Cán bộ", authority));
        return context.Object;
    }

    [Fact]
    public async Task Only_an_officer_who_signs_decisions_may_change_the_Treasury_account()
    {
        var repository = new Mock<ITreasuryReconciliationRepository>(MockBehavior.Strict);
        var command = new SaveWardTreasuryAccountCommand(new SaveTreasuryAccountRequest("7111", "KBNN khu vực XIII", null));

        var act = () => new SaveWardTreasuryAccountCommandHandler(Ward(null), repository.Object, new FixedClock(Now))
            .Handle(command, default);

        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public void A_Treasury_account_needs_a_number_and_the_Treasury_name()
    {
        var validator = new SaveWardTreasuryAccountCommandValidator();

        validator.Validate(new SaveWardTreasuryAccountCommand(new("3511.0.1059876", "KBNN khu vực XIII", "BIDV"))).IsValid.Should().BeTrue();
        validator.Validate(new SaveWardTreasuryAccountCommand(new("", "KBNN", null))).IsValid.Should().BeFalse();
        validator.Validate(new SaveWardTreasuryAccountCommand(new("7111", " ", null))).IsValid.Should().BeFalse();
        validator.Validate(new SaveWardTreasuryAccountCommand(new("71;11", "KBNN", null))).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Importing_a_statement_accepts_confirmed_receipts_and_records_fines_paid_without_one()
    {
        var reader = new Mock<ITreasuryStatementReader>();
        reader.Setup(x => x.Read(It.IsAny<Stream>())).Returns(
            [new TreasuryStatementLineInput(1, null, "KB-1", null, 500_000m, null),
             new TreasuryStatementLineInput(2, null, "FT2", "13/QĐ", 750_000m, null)]);
        var repository = new Mock<ITreasuryReconciliationRepository>();
        repository.Setup(x => x.ImportAsync(10, 3, "bang-ke.xlsx", It.IsAny<IReadOnlyList<TreasuryStatementLineInput>>(), Now, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TreasuryImportPlan(
                7,
                [
                    new TreasuryLineResult(1, null, "KB-1", null, 500_000m, null, TreasuryMatchResults.ReceiptAccepted, 8, 31, "Lan", null),
                    new TreasuryLineResult(2, null, "FT2", "13/QĐ", 750_000m, null, TreasuryMatchResults.PaidWithoutReceipt, 9, null, "Hùng", null),
                ],
                [31],
                [new TreasuryPaymentToRecord(9, "FT2", 2)]));
        var receipts = new Mock<IPenaltyReceiptRepository>();
        receipts.Setup(x => x.GetForReviewAsync(10, 31, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PenaltyReceiptReview(31, 8, "SUBMITTED", "KB-1", "UNPAID", 500_000m, 5));
        var finance = new Mock<IFinanceRepository>();

        var summary = await new ImportTreasuryStatementCommandHandler(
                Ward(null), reader.Object, repository.Object, receipts.Object, finance.Object, new FixedClock(Now))
            .Handle(new ImportTreasuryStatementCommand("C:\\Downloads\\bang-ke.xlsx", [1, 2, 3]), default);

        summary.AcceptedCount.Should().Be(1);
        summary.PaidWithoutReceiptCount.Should().Be(1);
        summary.UnmatchedCount.Should().Be(0);
        finance.Verify(x => x.RecordOfflinePaymentAsync(10, 3, null, 8, OfflinePaymentMethods.Treasury, "KB-1", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        finance.Verify(x => x.RecordOfflinePaymentAsync(10, 3, null, 9, OfflinePaymentMethods.Treasury, "FT2", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        receipts.Verify(x => x.DecideAsync(10, 3, 31, true, It.IsAny<string>(), Now, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task An_empty_statement_is_refused()
    {
        var reader = new Mock<ITreasuryStatementReader>();
        reader.Setup(x => x.Read(It.IsAny<Stream>())).Returns([]);
        var repository = new Mock<ITreasuryReconciliationRepository>(MockBehavior.Strict);

        var act = () => new ImportTreasuryStatementCommandHandler(
                Ward(null), reader.Object, repository.Object, Mock.Of<IPenaltyReceiptRepository>(), Mock.Of<IFinanceRepository>(), new FixedClock(Now))
            .Handle(new ImportTreasuryStatementCommand("bang-ke.xlsx", [1]), default);

        await act.Should().ThrowAsync<DomainRuleException>().WithMessage(TreasuryMessages.EmptyStatement);
    }

    [Fact]
    public void Only_an_xlsx_file_up_to_2_MB_is_imported()
    {
        var validator = new ImportTreasuryStatementCommandValidator();

        validator.Validate(new ImportTreasuryStatementCommand("bang-ke.xlsx", new byte[10])).IsValid.Should().BeTrue();
        validator.Validate(new ImportTreasuryStatementCommand("bang-ke.csv", new byte[10])).IsValid.Should().BeFalse();
        validator.Validate(new ImportTreasuryStatementCommand("bang-ke.xlsx", new byte[ImportTreasuryStatementCommandValidator.MaxBytes + 1]))
            .IsValid.Should().BeFalse();
    }

    // ------------------------------------------------------------------- penalty relief

    [Fact]
    public void A_reduction_needs_a_positive_whole_amount_a_decision_number_and_a_reason()
    {
        var validator = new ReducePenaltyCommandValidator();

        validator.Validate(new ReducePenaltyCommand(1, new ReducePenaltyRequest(250_000m, "07/QĐ-GP", "Hoàn cảnh khó khăn"))).IsValid.Should().BeTrue();
        validator.Validate(new ReducePenaltyCommand(1, new ReducePenaltyRequest(0m, "07/QĐ-GP", "Lý do"))).IsValid.Should().BeFalse();
        validator.Validate(new ReducePenaltyCommand(1, new ReducePenaltyRequest(250_000.5m, "07/QĐ-GP", "Lý do"))).IsValid.Should().BeFalse();
        validator.Validate(new ReducePenaltyCommand(1, new ReducePenaltyRequest(250_000m, "", "Lý do"))).IsValid.Should().BeFalse();
        validator.Validate(new ReducePenaltyCommand(1, new ReducePenaltyRequest(250_000m, "07/QĐ-GP", " "))).IsValid.Should().BeFalse();
    }

    // ----------------------------------------------------------------------- order refunds

    private static OrderRefundRow Refund(
        string status = "PENDING", string provider = "PAYOS", DateTime? requestedAt = null, DateTime? completedAt = null,
        DateTime? confirmedAt = null, DateTime? disputedAt = null) =>
        new(1, 5, "SB-1", 1, "Bún chả", "Khách A", 65_000m, "ORDER_REJECTED", provider, status,
            requestedAt ?? Now.AddHours(-1), completedAt, completedAt is null ? null : "FT1", null, confirmedAt, disputedAt,
            disputedAt is null ? null : "Chưa thấy", 42, null);

    [Fact]
    public void A_pending_payOS_refund_is_the_households_to_make_and_overdue_after_three_days()
    {
        var fresh = OrderRefundDto.From(Refund(), Now);
        fresh.CanComplete.Should().BeTrue();
        fresh.Overdue.Should().BeFalse();
        fresh.PaymentCode.Should().Be("SB42");
        fresh.DueAt.Should().Be(Now.AddHours(-1).AddDays(OrderRefundPolicy.DaysToRefund));

        OrderRefundDto.From(Refund(requestedAt: Now.AddDays(-4)), Now).Overdue.Should().BeTrue();
        // A wallet refund is not the household's: it is never "overdue" against the stall.
        var wallet = OrderRefundDto.From(Refund(provider: "MOMO", requestedAt: Now.AddDays(-4)), Now);
        wallet.CanComplete.Should().BeFalse();
        wallet.Overdue.Should().BeFalse();
        // A dispute restarts the clock.
        OrderRefundDto.From(Refund(requestedAt: Now.AddDays(-9), disputedAt: Now.AddDays(-1)), Now).Overdue.Should().BeFalse();
    }

    [Fact]
    public void The_customer_may_answer_a_recorded_refund_for_seven_days_once()
    {
        OrderRefundDto.From(Refund("SUCCESS", completedAt: Now.AddDays(-2)), Now).CanAnswer.Should().BeTrue();
        OrderRefundDto.From(Refund("SUCCESS", completedAt: Now.AddDays(-8)), Now).CanAnswer.Should().BeFalse();
        OrderRefundDto.From(Refund("SUCCESS", completedAt: Now.AddDays(-2), confirmedAt: Now), Now).CanAnswer.Should().BeFalse();
        OrderRefundDto.From(Refund(), Now).CanAnswer.Should().BeFalse();
    }

    [Fact]
    public void A_refund_needs_the_transfer_reference_and_not_received_needs_a_note()
    {
        new CompleteOrderRefundCommandValidator().Validate(new CompleteOrderRefundCommand(1, new("FT1", null, null))).IsValid.Should().BeTrue();
        new CompleteOrderRefundCommandValidator().Validate(new CompleteOrderRefundCommand(1, new(" ", null, null))).IsValid.Should().BeFalse();
        new AnswerOrderRefundCommandValidator().Validate(new AnswerOrderRefundCommand(5, new(true, null))).IsValid.Should().BeTrue();
        new AnswerOrderRefundCommandValidator().Validate(new AnswerOrderRefundCommand(5, new(false, null))).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task A_proof_file_must_be_the_households_own_upload()
    {
        var vendor = new Mock<IVendorContext>();
        vendor.Setup(x => x.RequireVendorIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(4);
        var user = new Mock<ICurrentUser>();
        user.SetupGet(x => x.UserId).Returns(5);
        var refunds = new Mock<IOrderRefundRepository>(MockBehavior.Strict);

        var act = () => new CompleteOrderRefundCommandHandler(vendor.Object, user.Object, refunds.Object, new FixedClock(Now))
            .Handle(new CompleteOrderRefundCommand(1, new("FT1", "/api/uploads/evidence/6/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.jpg", null)), default);

        await act.Should().ThrowAsync<DomainRuleException>().WithMessage(OrderRefundMessages.NotYours);
    }
}
