using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Features.Account.Email;
using StreetBiz.Application.Features.Notifications;
using StreetBiz.Infrastructure.Email;
using StreetBiz.Infrastructure.Notifications.Push;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;
using StreetBiz.Infrastructure.Security;
using StreetBiz.Infrastructure.Services;
using StreetBiz.Infrastructure.Tests.Support;
using static StreetBiz.Infrastructure.Tests.Support.SqliteTestDatabase;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>Transactional email: templates, proving an address, which notifications mail, permit expiry reminders.</summary>
public sealed class TransactionalEmailTests
{
    private const string VendorEmail = "chuho@example.com";

    private sealed class RecordingEmail : IEmailService
    {
        public List<(EmailTemplate Template, string To, IReadOnlyDictionary<string, string> Values)> Sent { get; } = [];
        public bool Refuse { get; set; }

        public Task SendTemplateAsync(EmailTemplate template, string toEmail, IReadOnlyDictionary<string, string> variables, CancellationToken cancellationToken = default)
        {
            if (Refuse) throw new EmailDeliveryException("refused");
            Sent.Add((template, toEmail, variables));
            return Task.CompletedTask;
        }
    }

    private sealed class Clock(DateTime utcNow) : IDateTimeProvider
    {
        public DateTime UtcNow { get; set; } = utcNow;
    }

    private sealed class NullPushQueue : IPushQueue
    {
        public void Enqueue(IEnumerable<PushMessage> messages) { }
    }

    private static AccountEmailService Accounts(SqliteTestDatabase db, IEmailService email, Clock clock) =>
        new(db.Db, email, clock, Options.Create(new OtpSettings { HashKey = "test-only-key" }), Options.Create(new EmailSettings()));

    private static string CodeIn(RecordingEmail email) => email.Sent[^1].Values["code"];

    // ---------------------------------------------------------------- templates

    [Fact]
    public void Every_template_renders_with_no_placeholder_left_and_values_html_encoded()
    {
        foreach (var template in Enum.GetValues<EmailTemplate>())
        {
            var anything = new DictionaryWithDefault("<b>X & Y</b>");
            var (subject, html) = EmailTemplateCatalog.Render(template, anything);

            Assert.DoesNotContain("{{", html);
            Assert.DoesNotContain("{{", subject);
            Assert.DoesNotContain("<b>X & Y</b>", html);
            Assert.Contains("&lt;b&gt;X &amp; Y&lt;/b&gt;", html);
            Assert.Contains("StreetBiz", html);
        }

        // The subject is plain text: encoding it would show "&amp;" in the inbox.
        var (decisionSubject, _) = EmailTemplateCatalog.Render(EmailTemplate.CaseDecision,
            new Dictionary<string, string> { ["subject"] = "Hồ sơ A & B đã được duyệt" });
        Assert.Equal("Hồ sơ A & B đã được duyệt", decisionSubject);
    }

    /// <summary>Answers every template variable with the same value.</summary>
    private sealed class DictionaryWithDefault(string value) : Dictionary<string, string>, IReadOnlyDictionary<string, string>
    {
        bool IReadOnlyDictionary<string, string>.TryGetValue(string key, out string result)
        {
            result = value;
            return true;
        }
    }

    // ---------------------------------------------------------------- proving an address

    [Fact]
    public async Task An_address_is_kept_only_after_its_code_comes_back()
    {
        using var db = await CreateAsync();
        var email = new RecordingEmail();
        var clock = new Clock(new DateTime(2026, 11, 30, 3, 0, 0, DateTimeKind.Utc));
        var accounts = Accounts(db, email, clock);

        var pending = await accounts.RequestCodeAsync(VendorA, VendorEmail, default);
        Assert.Null(pending.Email);
        Assert.False(pending.Verified);
        Assert.Equal(VendorEmail, pending.PendingEmail);
        var (template, to, values) = Assert.Single(email.Sent);
        Assert.Equal(EmailTemplate.EmailVerification, template);
        Assert.Equal(VendorEmail, to);
        Assert.Matches(@"^\d{6}$", values["code"]);

        // The code is stored hashed, never as typed.
        var stored = await db.NewContext().EmailVerifications.SingleAsync();
        Assert.NotEqual(System.Text.Encoding.UTF8.GetBytes(values["code"]), stored.code_hash);

        var wrong = values["code"] == "000000" ? "111111" : "000000";
        await Assert.ThrowsAsync<ValidationAppException>(() => accounts.VerifyAsync(VendorA, wrong, default));
        var proven = await accounts.VerifyAsync(VendorA, values["code"], default);

        Assert.Equal(VendorEmail, proven.Email);
        Assert.True(proven.Verified);
        Assert.Null(proven.PendingEmail);
        Assert.True(proven.NotificationsEnabled);
        // Used once.
        await Assert.ThrowsAsync<DomainRuleException>(() => accounts.VerifyAsync(VendorA, values["code"], default));
    }

    [Fact]
    public async Task Codes_are_rate_limited_expire_and_lock_after_five_wrong_tries()
    {
        using var db = await CreateAsync();
        var email = new RecordingEmail();
        var clock = new Clock(new DateTime(2026, 11, 30, 3, 0, 0, DateTimeKind.Utc));
        var accounts = Accounts(db, email, clock);

        await accounts.RequestCodeAsync(VendorA, VendorEmail, default);
        var tooSoon = await Assert.ThrowsAsync<TooManyRequestsException>(() => accounts.RequestCodeAsync(VendorA, VendorEmail, default));
        Assert.InRange(tooSoon.RetryAfterSeconds, 1, AccountEmailService.CooldownSeconds);

        clock.UtcNow = clock.UtcNow.AddMinutes(11);
        await Assert.ThrowsAsync<DomainRuleException>(() => accounts.VerifyAsync(VendorA, CodeIn(email), default));

        await accounts.RequestCodeAsync(VendorA, VendorEmail, default);
        var code = CodeIn(email);
        var wrong = code == "000000" ? "111111" : "000000";
        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<ValidationAppException>(() => accounts.VerifyAsync(VendorA, wrong, default));
        }

        // Locked: even the right code no longer works.
        await Assert.ThrowsAsync<DomainRuleException>(() => accounts.VerifyAsync(VendorA, code, default));
        Assert.Null((await accounts.GetAsync(VendorA, default)).Email);
    }

    [Fact]
    public async Task An_undelivered_code_is_not_left_pending_and_email_can_be_switched_off_or_removed()
    {
        using var db = await CreateAsync();
        var email = new RecordingEmail { Refuse = true };
        var clock = new Clock(new DateTime(2026, 11, 30, 3, 0, 0, DateTimeKind.Utc));
        var accounts = Accounts(db, email, clock);

        await Assert.ThrowsAsync<EmailDeliveryException>(() => accounts.RequestCodeAsync(VendorA, VendorEmail, default));
        Assert.Null((await accounts.GetAsync(VendorA, default)).PendingEmail);
        await Assert.ThrowsAsync<DomainRuleException>(() => accounts.SetNotificationsAsync(VendorA, true, default));

        email.Refuse = false;
        clock.UtcNow = clock.UtcNow.AddMinutes(2);
        await accounts.RequestCodeAsync(VendorA, VendorEmail, default);
        await accounts.VerifyAsync(VendorA, CodeIn(email), default);

        Assert.False((await accounts.SetNotificationsAsync(VendorA, false, default)).NotificationsEnabled);
        var removed = await accounts.RemoveAsync(VendorA, default);
        Assert.Null(removed.Email);
        Assert.False(removed.Verified);
    }

    // ---------------------------------------------------------------- which notifications mail

    private static async Task VerifiedEmail(SqliteTestDatabase db, long userId, bool enabled = true)
    {
        var user = await db.Db.UserAccounts.SingleAsync(u => u.user_id == userId);
        user.email = VendorEmail;
        user.email_verified_at = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        user.email_notifications_enabled = enabled;
        await db.Db.SaveChangesAsync();
    }

    private static async Task<PushMessage> Notify(SqliteTestDatabase db, long userId, string type, string entityType, long entityId, DateTime sentAt)
    {
        var row = new Notification
        {
            user_id = userId, notification_type = type, title = "t", body = "b",
            related_entity_type = entityType, related_entity_id = entityId, sent_at = sentAt,
        };
        db.Db.Notifications.Add(row);
        await db.Db.SaveChangesAsync();
        return new PushMessage(userId, row.notification_id, type, "t", "b", entityType, entityId);
    }

    private static NotificationEmailComposer Composer(SqliteTestDatabase db) =>
        new(db.NewContext(), Options.Create(new EmailSettings { FrontendBaseUrl = "https://app.test" }));

    [Fact]
    public async Task A_registration_decision_mails_the_owner_with_the_outcome_and_reason()
    {
        using var db = await CreateAsync();
        await VerifiedEmail(db, VendorA);
        var registration = await db.Db.BusinessRegistrations.SingleAsync(r => r.registration_id == RegistrationA);
        registration.registration_status = "MORE_INFORMATION_REQUIRED";
        registration.review_decision_reason = "Ảnh CCCD mặt sau bị mờ";
        await db.Db.SaveChangesAsync();
        var message = await Notify(db, VendorA, NotificationEmailKinds.RegistrationDecision, "BusinessRegistration", RegistrationA, DateTime.UtcNow);

        var mail = await Composer(db).ComposeAsync(message, default);

        Assert.NotNull(mail);
        Assert.Equal(EmailTemplate.CaseDecision, mail.Template);
        Assert.Equal(VendorEmail, mail.To);
        Assert.Equal("Cần bổ sung", mail.Values["statusLabel"]);
        Assert.Equal("Ảnh CCCD mặt sau bị mờ", mail.Values["reason"]);
        Assert.Equal("block", mail.Values["reasonDisplay"]);
        Assert.Equal("https://app.test/vendor/registrations/1", mail.Values["ctaUrl"]);
        Assert.Equal("User 10", mail.Values["userName"]);

        // The same kind of notification sent to someone else about this file (the ward) mails nothing.
        var toWard = await Notify(db, VendorB, NotificationEmailKinds.RegistrationDecision, "BusinessRegistration", RegistrationA, DateTime.UtcNow);
        await VerifiedEmail(db, VendorB);
        Assert.Null(await Composer(db).ComposeAsync(toWard, default));
    }

    [Fact]
    public async Task Nothing_is_mailed_without_a_verified_address_or_with_email_turned_off()
    {
        using var db = await CreateAsync();
        var message = await Notify(db, VendorA, NotificationEmailKinds.RegistrationDecision, "BusinessRegistration", RegistrationA, DateTime.UtcNow);
        Assert.Null(await Composer(db).ComposeAsync(message, default));

        var user = await db.Db.UserAccounts.SingleAsync(u => u.user_id == VendorA);
        user.email = VendorEmail; // typed but never proven
        await db.Db.SaveChangesAsync();
        Assert.Null(await Composer(db).ComposeAsync(message, default));

        await VerifiedEmail(db, VendorA, enabled: false);
        Assert.Null(await Composer(db).ComposeAsync(message, default));

        await VerifiedEmail(db, VendorA, enabled: true);
        Assert.NotNull(await Composer(db).ComposeAsync(message, default));
    }

    [Fact]
    public async Task A_paid_instalment_mails_a_receipt_but_a_reminder_about_it_does_not()
    {
        using var db = await CreateAsync();
        await VerifiedEmail(db, VendorA);
        var paidAt = new DateTime(2026, 11, 30, 4, 38, 0, DateTimeKind.Utc);
        var schedule = new FeeSchedule { contract_id = ContractA, revision = 1, total_amount = 1_550_000m, generated_at = paidAt.AddDays(-1) };
        db.Db.FeeSchedules.Add(schedule);
        await db.Db.SaveChangesAsync();
        var item = new FeeScheduleItem
        {
            fee_schedule_id = schedule.fee_schedule_id, due_date = new DateOnly(2026, 11, 30), amount = 1_550_000m,
            item_status = "PAID", paid_at = paidAt,
        };
        db.Db.FeeScheduleItems.Add(item);
        await db.Db.SaveChangesAsync();
        db.Db.Invoices.Add(new Invoice { invoice_number = "HD-2026-000040", fee_item_id = item.fee_item_id, vendor_id = VendorA, amount = 1_550_000m, issued_at = paidAt });
        db.Db.PaymentTransactions.Add(new PaymentTransaction
        {
            idempotency_key = "k1", payment_purpose = "RENTAL_FEE", fee_item_id = item.fee_item_id, provider = "ZALOPAY",
            amount = 1_550_000m, transaction_status = "SUCCESS", created_at = paidAt,
        });
        await db.Db.SaveChangesAsync();

        var receipt = await Notify(db, VendorA, "FEE", "FeeScheduleItem", item.fee_item_id, paidAt);
        var reminder = await Notify(db, VendorA, "FEE", "FeeScheduleItem", item.fee_item_id, paidAt.AddDays(-3));

        var mail = await Composer(db).ComposeAsync(receipt, default);
        Assert.NotNull(mail);
        Assert.Equal(EmailTemplate.PaymentReceipt, mail.Template);
        Assert.Equal("HD-2026-000040", mail.Values["invoiceNumber"]);
        Assert.Equal("1.550.000 đ", mail.Values["amount"]);
        Assert.Equal("ZaloPay", mail.Values["provider"]);
        Assert.Equal("11:38 30/11/2026", mail.Values["paidAt"]); // Đà Nẵng time
        Assert.Contains("S-01", mail.Values["detail"]);
        Assert.Null(await Composer(db).ComposeAsync(reminder, default));
    }

    [Fact]
    public void Only_the_mail_worthy_kinds_are_queued()
    {
        var queue = new NotificationEmailQueue();
        queue.Enqueue([
            new PushMessage(1, 1, "ORDER", "t", "b", "Order", 1),
            new PushMessage(1, 2, NotificationEmailKinds.PermitIssued, "t", "b", "RentalContract", 1),
            new PushMessage(1, 3, "FEE", "t", "b", "PaymentTransaction", 1), // a refund notice, not a receipt
            new PushMessage(1, 4, "PENALTY", "t", "b", "Penalty", 1),
        ]);

        var queued = new List<long>();
        while (queue.Reader.TryRead(out var message)) queued.Add(message.NotificationId);
        Assert.Equal([2, 4], queued);
    }

    [Fact]
    public async Task Only_committed_notifications_reach_the_email_queue()
    {
        using var database = await CreateAsync();
        var emails = new NotificationEmailQueue();
        await using var db = database.NewContext(new NotificationPushInterceptor(new NullPushQueue(), emails));

        await using (var rolledBack = await db.Database.BeginTransactionAsync())
        {
            db.Notifications.Add(new Notification { user_id = VendorA, notification_type = NotificationEmailKinds.PermitIssued, title = "t", body = "b", related_entity_type = "RentalContract", related_entity_id = ContractA });
            await db.SaveChangesAsync();
            await rolledBack.RollbackAsync();
        }
        Assert.False(emails.Reader.TryRead(out _));

        db.ChangeTracker.Clear();
        db.Notifications.Add(new Notification { user_id = VendorA, notification_type = NotificationEmailKinds.PermitIssued, title = "t", body = "b", related_entity_type = "RentalContract", related_entity_id = ContractA });
        await db.SaveChangesAsync();
        Assert.True(emails.Reader.TryRead(out var queued));
        Assert.Equal(NotificationEmailKinds.PermitIssued, queued.Type);
    }

    // ---------------------------------------------------------------- permit expiry reminders

    [Fact]
    public async Task A_permit_is_reminded_once_at_30_days_once_at_7_and_again_after_a_renewal()
    {
        using var db = await CreateAsync();
        // ContractA ends 2026-12-01 (Đà Nẵng date).
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 5, 2, 0, 0, TimeSpan.Zero));
        async Task<int> Sweep() => await new PermitExpiryReminderSweeper(db.NewContext(), clock).SweepAsync(default);

        Assert.Equal(1, await Sweep());   // 26 days left: the 30-day reminder
        Assert.Equal(0, await Sweep());   // not twice
        clock.SetUtcNow(new DateTimeOffset(2026, 11, 20, 2, 0, 0, TimeSpan.Zero));
        Assert.Equal(0, await Sweep());   // 11 days left: still the 30-day stage
        clock.SetUtcNow(new DateTimeOffset(2026, 11, 25, 2, 0, 0, TimeSpan.Zero));
        Assert.Equal(1, await Sweep());   // 6 days left: the 7-day reminder
        Assert.Equal(0, await Sweep());

        var reminder = await db.NewContext().Notifications
            .Where(n => n.notification_type == NotificationEmailKinds.PermitExpiring)
            .OrderBy(n => n.notification_id).LastAsync();
        Assert.Equal(VendorA, reminder.user_id);
        Assert.Equal(ContractA, reminder.related_entity_id);
        Assert.Contains("S-01", reminder.title);
        Assert.Contains("01/12/2026", reminder.body);

        // Renewed for three months: the next end date gets its own reminders.
        await using (var renew = db.NewContext())
        {
            var contract = await renew.RentalContracts.SingleAsync(c => c.contract_id == ContractA);
            contract.end_date = new DateOnly(2027, 3, 1);
            await renew.SaveChangesAsync();
        }
        Assert.Equal(0, await Sweep());   // 96 days left
        clock.SetUtcNow(new DateTimeOffset(2027, 2, 5, 2, 0, 0, TimeSpan.Zero));
        Assert.Equal(1, await Sweep());
    }

    [Fact]
    public async Task A_contract_that_starts_inside_the_last_week_gets_one_reminder_not_two()
    {
        using var db = await CreateAsync();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 2, 0, 0, TimeSpan.Zero)); // 4 days left
        Assert.Equal(1, await new PermitExpiryReminderSweeper(db.NewContext(), clock).SweepAsync(default));
        clock.Advance(TimeSpan.FromHours(6));
        Assert.Equal(0, await new PermitExpiryReminderSweeper(db.NewContext(), clock).SweepAsync(default));
    }

    [Fact]
    public async Task An_expiry_reminder_mails_the_days_left_and_the_renewal_link()
    {
        using var db = await CreateAsync();
        await VerifiedEmail(db, VendorA);
        var message = await Notify(db, VendorA, NotificationEmailKinds.PermitExpiring, "RentalContract", ContractA, DateTime.UtcNow);

        var mail = await Composer(db).ComposeAsync(message, default);

        Assert.NotNull(mail);
        Assert.Equal(EmailTemplate.PermitExpiring, mail.Template);
        Assert.Equal("S-01", mail.Values["slotCode"]);
        Assert.Equal("01/12/2026", mail.Values["endDate"]);
        Assert.Equal("https://app.test/vendor/slots/contracts/1/renewal", mail.Values["ctaUrl"]);
    }
}
