using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.TaxRegistration;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// Bước 6: a stand-in for the tax registration (đăng ký thuế) -- it never calls a real tax service.
/// It checks only the bare minimum, takes the managing tax office from WardTaxOffices and issues
/// "SIM" + 10 digits, unique among simulated codes.
/// </summary>
public sealed class SimulatedTaxRegistrationGateway(StreetBizDbContext db) : ITaxRegistrationGateway
{
    public async Task<TaxRegistrationResult> RegisterAsync(TaxRegistrationRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.OwnerIdNumber) || request.OwnerIdNumber.Trim().Length != 12
            || !request.OwnerIdNumber.Trim().All(char.IsAsciiDigit))
        {
            return TaxRegistrationResult.Failed("Số định danh cá nhân của chủ hộ không hợp lệ (cần 12 chữ số).");
        }
        if (string.IsNullOrWhiteSpace(request.HouseholdName))
        {
            return TaxRegistrationResult.Failed("Thiếu tên hộ kinh doanh.");
        }
        if (string.IsNullOrWhiteSpace(request.BusinessLine))
        {
            return TaxRegistrationResult.Failed("Thiếu ngành, nghề kinh doanh.");
        }

        var office = await db.WardTaxOffices.AsNoTracking()
            .Where(o => o.ward_unit_id == request.WardUnitId)
            .Select(o => o.tax_office_name)
            .SingleOrDefaultAsync(ct);
        if (office is null)
        {
            return TaxRegistrationResult.Failed("Chưa xác định được cơ quan thuế quản lý của phường (WardTaxOffices).");
        }

        for (var attempt = 0; attempt < 10; attempt++)
        {
            var code = "SIM" + RandomNumberGenerator.GetInt32(0, 1_000_000_000).ToString("D9", CultureInfo.InvariantCulture)
                + RandomNumberGenerator.GetInt32(0, 10).ToString(CultureInfo.InvariantCulture);
            if (!await db.BusinessRegistrations.AsNoTracking().AnyAsync(r => r.household_business_code == code, ct))
            {
                return TaxRegistrationResult.Issued(code, office);
            }
        }
        return TaxRegistrationResult.Failed("Không cấp được mã số, vui lòng thử lại.");
    }
}

/// <summary>Bước 6: finishes an approval -- the code, the certificate, the tax-office notice.</summary>
public sealed class TaxRegistrationProcessor(
    StreetBizDbContext db,
    ITaxRegistrationGateway gateway,
    IRegistrationOfficialDocuments documents,
    IOptions<TaxRegistrationOptions> options,
    TimeProvider clock,
    ILogger<TaxRegistrationProcessor> logger,
    Application.Features.VendorLevels.IVendorLevelService? vendorLevels = null) : ITaxRegistrationProcessor
{
    public async Task<int> ProcessDueAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime.AddSeconds(-Math.Max(0, options.Value.DelaySeconds));
        var due = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.registration_status == RegistrationStatuses.AwaitingTaxCode
                && (r.reviewed_at == null || r.reviewed_at <= cutoff))
            .OrderBy(r => r.reviewed_at)
            .Select(r => r.registration_id)
            .Take(50)
            .ToListAsync(ct);
        foreach (var id in due)
        {
            await ProcessAsync(id, ct);
        }
        return due.Count;
    }

    public async Task<bool> ProcessAsync(long registrationId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var reg = await db.BusinessRegistrations.AsNoTracking()
            .Include(r => r.vendor).ThenInclude(v => v.user)
            .SingleOrDefaultAsync(r => r.registration_id == registrationId, ct);
        if (reg is null || reg.registration_status != RegistrationStatuses.AwaitingTaxCode)
        {
            return false;
        }

        TaxRegistrationResult result;
        try
        {
            result = await gateway.RegisterAsync(new TaxRegistrationRequest(
                reg.registration_id,
                reg.ward_unit_id,
                reg.household_business_name ?? reg.display_name,
                reg.vendor?.user?.full_name ?? reg.display_name,
                reg.id_number,
                reg.business_line,
                reg.declared_address), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Tax registration gateway failed ({ErrorType}).", ex.GetType().Name);
            result = TaxRegistrationResult.Failed("Cổng đăng ký thuế không phản hồi.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var approver = reg.reviewed_by ?? 0;
        var signer = await db.UserAccounts.AsNoTracking()
            .Where(u => u.user_id == approver)
            .Select(u => new { u.full_name, u.phone_number, u.sanction_authority_title })
            .SingleOrDefaultAsync(ct);

        if (!result.Success)
        {
            var moved = await db.BusinessRegistrations
                .Where(r => r.registration_id == registrationId && r.registration_status == RegistrationStatuses.AwaitingTaxCode)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.registration_status, RegistrationStatuses.PendingApproval)
                    .SetProperty(r => r.review_decision_reason, "Cấp mã số hộ kinh doanh không thành công: " + result.Error)
                    .SetProperty(r => r.updated_at, now), ct);
            if (moved != 1)
            {
                return false;
            }
            if (approver > 0)
            {
                db.RegistrationReviews.Add(new RegistrationReview
                {
                    registration_id = registrationId,
                    step = ReviewSteps.Tax,
                    officer_id = approver,
                    outcome = ReviewOutcomes.TaxCodeFailed,
                    opinion = result.Error,
                    created_at = now,
                });
                db.Notifications.Add(new Notification
                {
                    user_id = approver,
                    notification_type = "WARD_WORK",
                    title = "Cấp mã số hộ kinh doanh không thành công",
                    body = $"Hồ sơ '{reg.display_name}' đã trở lại Chờ phê duyệt: {result.Error}",
                    related_entity_type = "BusinessRegistration",
                    related_entity_id = registrationId,
                    is_read = false,
                    sent_at = now,
                });
                await db.SaveChangesAsync(ct);
            }
            return false;
        }

        var certificate = HkdProcedure.CertificateNumber(reg.ward_unit_id, reg.registration_id);
        var signedBy = signer is null
            ? null
            : $"{signer.sanction_authority_title ?? "Lãnh đạo UBND phường"} - {signer.full_name ?? signer.phone_number}";
        var approved = await db.BusinessRegistrations
            .Where(r => r.registration_id == registrationId && r.registration_status == RegistrationStatuses.AwaitingTaxCode)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.registration_status, RegistrationStatuses.Approved)
                .SetProperty(r => r.household_business_code, result.HouseholdBusinessCode)
                .SetProperty(r => r.certificate_source, CertificateSources.Simulated)
                .SetProperty(r => r.certificate_number, certificate)
                .SetProperty(r => r.certificate_issued_at, now)
                .SetProperty(r => r.certificate_signed_by, signedBy)
                .SetProperty(r => r.managing_tax_office, result.ManagingTaxOffice)
                .SetProperty(r => r.updated_at, now), ct);
        if (approved != 1)
        {
            return false;
        }

        if (approver > 0)
        {
            db.RegistrationReviews.Add(new RegistrationReview
            {
                registration_id = registrationId,
                step = ReviewSteps.Tax,
                officer_id = approver,
                outcome = ReviewOutcomes.TaxCodeIssued,
                opinion = $"Mã số hộ kinh doanh {result.HouseholdBusinessCode} (mô phỏng); cơ quan thuế quản lý: {result.ManagingTaxOffice}.",
                created_at = now,
            });
        }
        await WardComplianceService.AddHeadOfficeAsync(db, reg, approver, now, ct);
        if (reg.vendor?.user_id is { } vendorUser and > 0)
        {
            db.Notifications.Add(new Notification
            {
                user_id = vendorUser,
                notification_type = "ENROLLMENT_STATUS_UPDATE",
                title = "Đã cấp Giấy chứng nhận đăng ký hộ kinh doanh",
                body = $"Hộ kinh doanh '{reg.display_name}' đã được cấp mã số {result.HouseholdBusinessCode} và Giấy chứng nhận số {certificate}. "
                    + $"Cơ quan thuế quản lý: {result.ManagingTaxOffice}. Tải giấy chứng nhận và thông báo cơ quan thuế trong mục Văn bản của hồ sơ.",
                related_entity_type = "BusinessRegistration",
                related_entity_id = registrationId,
                is_read = false,
                sent_at = now,
            });
        }
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = approver > 0 ? approver : reg.vendor!.user_id,
            action = "ENROLLMENT_APPROVED",
            entity_type = "BusinessRegistration",
            entity_id = registrationId,
            details = $"Cấp mã số hộ kinh doanh {result.HouseholdBusinessCode} (mô phỏng), Giấy chứng nhận {certificate}.",
            created_at = now,
        });
        await db.SaveChangesAsync(ct);

        foreach (var kind in new[] { RegistrationDocumentKinds.Certificate, RegistrationDocumentKinds.TaxNotice })
        {
            try
            {
                await documents.IssueAsync(registrationId, kind, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Issuing {Kind} for registration {Id} failed ({ErrorType}).", kind, registrationId, ex.GetType().Name);
            }
        }
        if (vendorLevels is not null)
        {
            // Bước 8: the certificate is what level 2 needs.
            await vendorLevels.RecalculateAsync(reg.vendor_id, "REGISTRATION_APPROVED", approver > 0 ? approver : null, ct);
        }
        return true;
    }
}

/// <summary>Bước 6: asks the (simulated) tax registration for the codes of approved files, every few seconds.</summary>
public sealed class TaxRegistrationWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<TaxRegistrationOptions> options,
    TimeProvider clock,
    ILogger<TaxRegistrationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.WorkerEnabled)
        {
            return;
        }
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.Value.PollSeconds)), clock);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var done = await scope.ServiceProvider.GetRequiredService<ITaxRegistrationProcessor>().ProcessDueAsync(stoppingToken);
                    if (done > 0)
                    {
                        logger.LogInformation("Tax registration processed {Count} file(s).", done.ToString(CultureInfo.InvariantCulture));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning("Tax registration run deferred ({ErrorType}).", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}

/// <summary>Bước 6: what the certificate's QR opens -- code, name, business line, ward, status. Nothing personal.</summary>
public sealed class PublicHouseholdLookup(StreetBizDbContext db) : IPublicHouseholdLookup
{
    public async Task<PublicHouseholdDto?> FindAsync(string code, CancellationToken ct)
    {
        var row = await db.BusinessRegistrations.AsNoTracking()
            .Where(r => r.household_business_code == code && r.certificate_source != null
                && (r.registration_status == RegistrationStatuses.Approved
                    || r.registration_status == RegistrationStatuses.Suspended
                    || r.registration_status == RegistrationStatuses.Terminated))
            .OrderByDescending(r => r.certificate_issued_at)
            .Select(r => new
            {
                r.household_business_code,
                r.household_business_name,
                r.display_name,
                r.business_line,
                Ward = r.AdministrativeUnit != null ? r.AdministrativeUnit.unit_name : null,
                r.registration_status,
                r.certificate_source,
            })
            .FirstOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }
        var label = row.registration_status switch
        {
            RegistrationStatuses.Approved => "Đang hoạt động",
            RegistrationStatuses.Suspended => "Tạm ngừng kinh doanh",
            _ => "Đã chấm dứt hoạt động",
        };
        return new PublicHouseholdDto(
            row.household_business_code!,
            row.household_business_name ?? row.display_name,
            row.business_line,
            row.Ward ?? "",
            row.registration_status,
            label,
            row.certificate_source == CertificateSources.Simulated);
    }
}
