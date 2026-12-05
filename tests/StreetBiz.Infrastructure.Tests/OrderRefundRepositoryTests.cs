using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Features.OrderRefunds;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// Refunds of orders paid straight to a household by payOS: the household records the transfer it
/// made, the customer confirms or disputes it, and a stall that leaves one unmade takes no order.
/// </summary>
public sealed class OrderRefundRepositoryTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 3, 0, 0, DateTimeKind.Utc);
    private const string Proof = "/api/uploads/evidence/1/0123456789abcdef0123456789abcdef.jpg";

    [Fact]
    public async Task The_household_sees_its_refunds_with_the_account_the_customer_paid_from()
    {
        using var f = await Fixture.Create();

        var rows = await f.Repository.ListForVendorAsync(1, null, default);

        var refund = Assert.Single(rows);
        Assert.Equal("ORDER-TEST", refund.OrderCode);
        Assert.Equal(25000m, refund.Amount);
        Assert.Equal(OrderRefundStatuses.Pending, refund.Status);
        Assert.Equal("0123456789", refund.Payer?.AccountNumber);
        Assert.Equal("NGUYEN VAN KHACH", refund.Payer?.AccountName);
        Assert.Empty(await f.Repository.ListForVendorAsync(2, null, default));
    }

    [Fact]
    public async Task Recording_a_refund_settles_it_and_tells_the_customer()
    {
        using var f = await Fixture.Create();

        var row = await f.Repository.CompleteAsync(1, 1, 1, new CompleteOrderRefund("FT2633800001", Proof, null), Now, default);

        Assert.Equal(OrderRefundStatuses.Success, row.Status);
        Assert.Equal("FT2633800001", row.Reference);
        Assert.Equal(Proof, row.ProofUrl);
        Assert.Equal(Now, row.CompletedAt);
        var stored = await f.Db.RefundTransactions.SingleAsync();
        Assert.Equal(1, stored.refunded_by);
        Assert.Contains(await f.Db.Notifications.ToListAsync(), n => n.user_id == 2 && n.title == "Quán đã hoàn tiền");
        Assert.True(await f.Repository.ProofBelongsToCustomerAsync(Proof, 2, default));
        Assert.False(await f.Repository.ProofBelongsToCustomerAsync(Proof, 3, default));

        await Assert.ThrowsAsync<ConflictException>(() =>
            f.Repository.CompleteAsync(1, 1, 1, new CompleteOrderRefund("FT-AGAIN", null, null), Now, default));
    }

    [Fact]
    public async Task Another_household_cannot_record_the_refund()
    {
        using var f = await Fixture.Create();

        await Assert.ThrowsAsync<NotFoundException>(() =>
            f.Repository.CompleteAsync(2, 9, 1, new CompleteOrderRefund("FT1", null, null), Now, default));
    }

    [Fact]
    public async Task A_platform_wallet_refund_is_not_the_households_to_make()
    {
        using var f = await Fixture.Create(provider: "MOMO");

        await Assert.ThrowsAsync<DomainRuleException>(() =>
            f.Repository.CompleteAsync(1, 1, 1, new CompleteOrderRefund("FT1", null, null), Now, default));
    }

    [Fact]
    public async Task The_customer_confirms_once()
    {
        using var f = await Fixture.Create();
        await f.Repository.CompleteAsync(1, 1, 1, new CompleteOrderRefund("FT1", null, null), Now, default);

        var row = await f.Repository.AnswerAsync(2, 1, received: true, null, Now.AddHours(2), default);

        Assert.Equal(Now.AddHours(2), row.CustomerConfirmedAt);
        Assert.Equal(OrderRefundStatuses.Success, row.Status);
        await Assert.ThrowsAsync<ConflictException>(() =>
            f.Repository.AnswerAsync(2, 1, received: false, "Chưa thấy", Now.AddHours(3), default));
    }

    [Fact]
    public async Task Not_received_reopens_the_refund_and_restarts_the_households_deadline()
    {
        using var f = await Fixture.Create(requestedAt: Now.AddDays(-5));
        await f.Repository.CompleteAsync(1, 1, 1, new CompleteOrderRefund("FT1", null, null), Now.AddDays(-4), default);

        var row = await f.Repository.AnswerAsync(2, 1, received: false, "Tài khoản Vietcombank chưa thấy tiền", Now, default);

        Assert.Equal(OrderRefundStatuses.Pending, row.Status);
        Assert.Null(row.CompletedAt);
        Assert.Equal(Now, row.DisputedAt);
        Assert.Equal("Tài khoản Vietcombank chưa thấy tiền", row.DisputeNote);
        Assert.Contains(await f.Db.Notifications.ToListAsync(), n => n.user_id == 1 && n.title == "Khách chưa nhận được tiền hoàn");
        // Requested five days ago, but disputed just now: the household has its full deadline again.
        Assert.False(await f.Repository.StorefrontHasOverdueRefundAsync(1, Now.AddDays(1), default));
        Assert.True(await f.Repository.StorefrontHasOverdueRefundAsync(1, Now.AddDays(OrderRefundPolicy.DaysToRefund + 1), default));
    }

    [Fact]
    public async Task A_dispute_after_the_window_is_refused()
    {
        using var f = await Fixture.Create();
        await f.Repository.CompleteAsync(1, 1, 1, new CompleteOrderRefund("FT1", null, null), Now, default);

        await Assert.ThrowsAsync<DomainRuleException>(() =>
            f.Repository.AnswerAsync(2, 1, received: false, "Chưa thấy", Now.AddDays(OrderRefundPolicy.DaysToDispute + 1), default));
    }

    [Fact]
    public async Task A_stall_with_an_overdue_refund_takes_no_online_order()
    {
        var clock = new FixedClock(Now);
        using var f = await Fixture.Create(requestedAt: Now.AddDays(-(OrderRefundPolicy.DaysToRefund + 1)), clock: clock);
        var cart = new ShoppingCart { customer_user_id = 2, storefront_id = 1, cart_status = "ACTIVE", created_at = Now };
        cart.ShoppingCartItems.Add(new ShoppingCartItem { menu_item_id = 1, quantity = 1 });
        f.Db.ShoppingCarts.Add(cart);
        await f.Db.SaveChangesAsync();

        Assert.True(await f.Repository.StorefrontHasOverdueRefundAsync(1, Now, default));
        var commerce = new CommerceRepository(f.Db, clock);
        var result = await commerce.CheckoutAsync(2, cart.cart_id, "PAYOS", "after-overdue", default);

        Assert.Equal(OrderMutationOutcome.RefundOverdue, result.Outcome);
    }

    [Fact]
    public void The_payer_is_read_from_a_status_answer_too()
    {
        var payer = OrderRefundRepository.PayerOf(
            """{"amount":25000,"transactions":[{"reference":"FT1","counterAccountNumber":"999","counterAccountName":"KHACH","counterAccountBankName":"MB Bank"}]}""");

        Assert.Equal(new RefundPayerAccount("MB Bank", "999", "KHACH"), payer);
        Assert.Null(OrderRefundRepository.PayerOf("""{"code":"00","data":{"reference":"FT1"}}"""));
        Assert.Null(OrderRefundRepository.PayerOf("not json"));
    }

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly SqliteConnection connection = new("Data Source=:memory:");
        public TestContext Db { get; private set; } = null!;
        public OrderRefundRepository Repository { get; private set; } = null!;

        public static async Task<Fixture> Create(string provider = "PAYOS", DateTime? requestedAt = null, TimeProvider? clock = null)
        {
            var f = new Fixture();
            await f.connection.OpenAsync();
            f.Db = new TestContext(new DbContextOptionsBuilder<StreetBizDbContext>().UseSqlite(f.connection).Options);
            await f.Db.Database.EnsureCreatedAsync();
            f.Repository = new OrderRefundRepository(f.Db);
            var today = DateOnly.FromDateTime((clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
            f.Db.Roles.AddRange(new Role { role_code = "VENDOR", role_name = "Vendor" }, new Role { role_code = "CUSTOMER", role_name = "Customer" });
            f.Db.AdministrativeUnits.Add(new AdministrativeUnit { unit_id = 1, unit_type = "WARD", unit_name = "Ward" });
            foreach (var id in new long[] { 1, 2, 3 })
            {
                f.Db.UserAccounts.Add(new UserAccount { user_id = id, phone_number = $"090000000{id}", password_hash = "test-only", full_name = id == 2 ? "Khách A" : "Tester", role_code = id == 2 ? "CUSTOMER" : "VENDOR", account_status = "ACTIVE" });
            }

            f.Db.Vendors.AddRange(new Vendor { vendor_id = 1, user_id = 1 }, new Vendor { vendor_id = 2, user_id = 3 });
            f.Db.PricingZones.Add(new PricingZone { zone_id = 1, ward_unit_id = 1, zone_name = "Zone", created_by = 1 });
            f.Db.BusinessRegistrations.Add(new BusinessRegistration { registration_id = 1, vendor_id = 1, ward_unit_id = 1, vendor_type = "ITINERANT", display_name = "Vendor", declared_address = "12 Nguyễn Văn Linh", registration_status = "APPROVED" });
            f.Db.SidewalkSlots.Add(new SidewalkSlot { slot_id = 1, zone_id = 1, slot_code = "SLOT", source = "WARD_DEFINED", slot_status = "ACTIVE" });
            f.Db.RentalApplications.Add(new RentalApplication { application_id = 1, registration_id = 1, slot_id = 1, application_method = "MANUAL_SELECTED", application_status = "APPROVED" });
            f.Db.RentalContracts.Add(new RentalContract { contract_id = 1, application_id = 1, slot_id = 1, vendor_id = 1, start_date = today.AddDays(-1), end_date = today.AddDays(30), contract_status = "ACTIVE" });
            f.Db.Storefronts.Add(new Storefront { storefront_id = 1, registration_id = 1, contract_id = 1, storefront_name = "Store", availability_status = "OPEN" });
            f.Db.FoodCategories.Add(new FoodCategory { category_id = 1, category_name = "Food" });
            f.Db.MenuItems.Add(new MenuItem { menu_item_id = 1, storefront_id = 1, category_id = 1, item_name = "Meal", unit_price = 25000, availability_status = "AVAILABLE" });
            f.Db.Orders.Add(new Order { order_id = 1, order_code = "ORDER-TEST", customer_user_id = 2, storefront_id = 1, order_status = "CANCELLED", total_amount = 25000, subtotal_amount = 25000 });
            f.Db.PaymentTransactions.Add(new PaymentTransaction { transaction_id = 1, order_id = 1, idempotency_key = "PAY-TEST", payment_purpose = "ORDER", provider = provider, amount = 25000, transaction_status = "SUCCESS", provider_reference = "PAYOS-1001" });
            f.Db.PaymentCallbackEvents.Add(new PaymentCallbackEvent
            {
                provider = provider,
                provider_reference = "PAYOS-1001",
                transaction_id = 1,
                raw_payload = """{"code":"00","data":{"orderCode":1001,"amount":25000,"reference":"FT1","counterAccountNumber":"0123456789","counterAccountName":"NGUYEN VAN KHACH","counterAccountBankId":"970436"},"signature":"x"}""",
                signature_valid = true,
                processing_result = "APPLIED",
                received_at = Now.AddDays(-6),
            });
            f.Db.RefundTransactions.Add(new RefundTransaction
            {
                refund_id = 1,
                order_id = 1,
                payment_transaction_id = 1,
                idempotency_key = "ORDER_CANCELLED-1",
                amount = 25000,
                refund_reason = "ORDER_CANCELLED",
                provider = provider,
                refund_status = "PENDING",
                requested_at = requestedAt ?? Now.AddHours(-1),
            });
            await f.Db.SaveChangesAsync();
            f.Db.ChangeTracker.Clear();
            return f;
        }

        public void Dispose()
        {
            Db.Dispose();
            connection.Dispose();
        }
    }

    private sealed class TestContext(DbContextOptions<StreetBizDbContext> options) : StreetBizDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            foreach (var entity in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entity.GetProperties())
                {
                    if (property.GetComputedColumnSql() is not null)
                    {
                        property.SetComputedColumnSql(null);
                        property.ValueGenerated = ValueGenerated.Never;
                    }

                    property.SetDefaultValueSql(null);
                    if (property.ClrType == typeof(decimal) || property.ClrType == typeof(decimal?))
                    {
                        modelBuilder.Entity(entity.ClrType).Property(property.Name).HasConversion<double>();
                    }
                }
            }
        }
    }
}
