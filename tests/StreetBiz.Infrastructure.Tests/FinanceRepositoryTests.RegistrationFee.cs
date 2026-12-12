using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.Finance;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// Bước 4: the registration fee paid by payOS. The webhook (here as the callback data the payOS
/// handler passes on) files the draft once the fee is in, and leaves it a draft when it is not.
/// </summary>
public sealed partial class FinanceRepositoryTests
{
    private const long FeeDraft = 50;
    // A household of its own: one live registration per account (vendor 10 already has one).
    private const long FeeVendor = 30;

    private static async Task<RegistrationFeeCheckoutRow> OpenRegistrationFee(Fixture f, string key = "regfee-1")
    {
        f.Db.UserAccounts.Add(new UserAccount
        {
            user_id = FeeVendor, phone_number = "0900000030", password_hash = "test-only", full_name = "Cô Ba",
            role_code = "VENDOR", ward_unit_id = 1, account_status = "ACTIVE",
        });
        f.Db.Vendors.Add(new Vendor { vendor_id = FeeVendor, user_id = FeeVendor });
        f.Db.BusinessRegistrations.Add(new BusinessRegistration
        {
            registration_id = FeeDraft, vendor_id = FeeVendor, ward_unit_id = 1, vendor_type = "FIXED_STOREFRONT",
            display_name = "Bánh mì Cô Ba", declared_address = "12 Lê Duẩn", registration_status = RegistrationStatuses.Draft,
            entry_route = EntryRoutes.NewRegistration,
        });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        return await new RegistrationFeeRepository(f.Db, new FixedClock(MorningOf26th))
            .OpenCheckoutAsync(FeeDraft, 100_000m, key, default);
    }

    [Fact]
    public async Task A_paid_registration_fee_files_the_draft_and_tells_the_household_and_the_ward()
    {
        using var f = await Fixture.Create();
        var checkout = await OpenRegistrationFee(f);

        var result = await f.Repository().ApplyPaymentCallbackAsync(new PaymentCallbackData(
            PaymentProviders.PayOs, "PAYOS-REF-1", checkout.IdempotencyKey, 100_000m, PaymentStatuses.Success, "{}", true), default);

        Assert.Equal(PaymentCallbackOutcome.Applied, result.Outcome);
        var reg = await f.Db.BusinessRegistrations.AsNoTracking().SingleAsync(r => r.registration_id == FeeDraft);
        Assert.Equal(RegistrationStatuses.Submitted, reg.registration_status);
        Assert.Equal(HkdProcedure.FeePaid, reg.fee_status);
        Assert.Equal(100_000m, reg.fee_amount);
        Assert.Equal("PAYOS-REF-1", reg.fee_receipt_number);
        Assert.Equal(checkout.TransactionId, reg.fee_payment_id);
        Assert.NotNull(reg.fee_paid_at);
        Assert.NotNull(reg.submitted_at);
        Assert.Equal(1, reg.filing_count);
        // The ward receives it later; only then does it get a receipt number and due day.
        Assert.Null(reg.receipt_number);
        Assert.Equal(PaymentStatuses.Success,
            (await f.Db.PaymentTransactions.AsNoTracking().SingleAsync(t => t.transaction_id == checkout.TransactionId)).transaction_status);

        var notices = await f.Db.Notifications.AsNoTracking().ToListAsync();
        Assert.Contains(notices, n => n.user_id == FeeVendor && n.title == "Đã nhận lệ phí đăng ký");
        Assert.Contains(notices, n => n.user_id == 1 && n.title == "Có hồ sơ điểm bán mới");
        Assert.True(await f.Db.AuditLogs.AnyAsync(a => a.action == "ENROLLMENT_FEE_PAID" && a.entity_id == FeeDraft));
        // No invoice: the ward's fee receipt is the payOS reference.
        Assert.Empty(await f.Db.Invoices.AsNoTracking().Where(i => i.amount == 100_000m).ToListAsync());

        var again = await f.Repository().ApplyPaymentCallbackAsync(new PaymentCallbackData(
            PaymentProviders.PayOs, "PAYOS-REF-1", checkout.IdempotencyKey, 100_000m, PaymentStatuses.Success, "{}", true), default);
        Assert.Equal(PaymentCallbackOutcome.Duplicate, again.Outcome);
        Assert.Equal(1, (await f.Db.BusinessRegistrations.AsNoTracking().SingleAsync(r => r.registration_id == FeeDraft)).filing_count);
    }

    [Fact]
    public async Task A_failed_registration_fee_leaves_the_draft_unfiled_and_says_so()
    {
        using var f = await Fixture.Create();
        var checkout = await OpenRegistrationFee(f);

        var result = await f.Repository().ApplyPaymentCallbackAsync(new PaymentCallbackData(
            PaymentProviders.PayOs, "PAYOS-REF-1", checkout.IdempotencyKey, 100_000m, PaymentStatuses.Failed, "{}", true), default);

        Assert.Equal(PaymentCallbackOutcome.Applied, result.Outcome);
        var reg = await f.Db.BusinessRegistrations.AsNoTracking().SingleAsync(r => r.registration_id == FeeDraft);
        Assert.Equal(RegistrationStatuses.Draft, reg.registration_status);
        Assert.Null(reg.fee_status);
        Assert.Null(reg.submitted_at);
        Assert.Equal(PaymentStatuses.Failed,
            (await f.Db.PaymentTransactions.AsNoTracking().SingleAsync(t => t.transaction_id == checkout.TransactionId)).transaction_status);
        var notice = await f.Db.Notifications.AsNoTracking().SingleAsync(n => n.user_id == FeeVendor);
        Assert.Equal("Thanh toán lệ phí đăng ký không thành công", notice.title);
    }

    [Fact]
    public async Task A_second_payment_of_a_fee_already_paid_is_marked_for_refund_and_files_nothing_twice()
    {
        using var f = await Fixture.Create();
        var first = await OpenRegistrationFee(f, "regfee-1");
        await f.Repository().ApplyPaymentCallbackAsync(new PaymentCallbackData(
            PaymentProviders.PayOs, "PAYOS-REF-1", first.IdempotencyKey, 100_000m, PaymentStatuses.Success, "{}", true), default);
        // Another tab had opened its own link before the first was paid.
        f.Db.PaymentTransactions.Add(new PaymentTransaction
        {
            idempotency_key = "regfee-2", payment_purpose = PaymentPurposes.RegistrationFee, registration_id = FeeDraft,
            provider = PaymentProviders.PayOs, amount = 100_000m, transaction_status = PaymentStatuses.Pending,
            created_at = MorningOf26th.UtcDateTime,
        });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();

        await f.Repository().ApplyPaymentCallbackAsync(new PaymentCallbackData(
            PaymentProviders.PayOs, "PAYOS-REF-2", "regfee-2", 100_000m, PaymentStatuses.Success, "{}", true), default);

        Assert.Equal(PaymentStatuses.RefundRequired,
            (await f.Db.PaymentTransactions.AsNoTracking().SingleAsync(t => t.idempotency_key == "regfee-2")).transaction_status);
        var reg = await f.Db.BusinessRegistrations.AsNoTracking().SingleAsync(r => r.registration_id == FeeDraft);
        Assert.Equal(1, reg.filing_count);
        Assert.Equal(first.TransactionId, reg.fee_payment_id);
    }

    [Fact]
    public async Task The_sandbox_confirm_settles_a_registration_fee_only_for_its_own_household()
    {
        using var f = await Fixture.Create();
        var checkout = await OpenRegistrationFee(f);

        await Assert.ThrowsAsync<NotFoundException>(() => f.Repository().ConfirmSandboxSuccessAsync(Vendor, checkout.TransactionId, default));
        Assert.NotNull(await f.Repository().GetVendorPaymentAsync(FeeVendor, checkout.TransactionId, default));

        await f.Repository().ConfirmSandboxSuccessAsync(FeeVendor, checkout.TransactionId, default);

        Assert.Equal(RegistrationStatuses.Submitted,
            (await f.Db.BusinessRegistrations.AsNoTracking().SingleAsync(r => r.registration_id == FeeDraft)).registration_status);
    }
}
