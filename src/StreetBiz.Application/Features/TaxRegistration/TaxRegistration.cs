using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.TaxRegistration;

// Bước 6: after the approver's APPROVE the file waits for its household business code
// (AWAITING_TAX_CODE). The code comes from a tax registration gateway; this project only has a
// SIMULATED one -- no real tax service is ever called. On success the file is APPROVED and the
// certificate and the tax-office notice are issued; on a gateway error it goes back to the approver.

public sealed record TaxRegistrationRequest(
    long RegistrationId,
    int WardUnitId,
    string HouseholdName,
    string OwnerName,
    string? OwnerIdNumber,
    string? BusinessLine,
    string? Address);

public sealed record TaxRegistrationResult(bool Success, string? HouseholdBusinessCode, string? ManagingTaxOffice, string? Error)
{
    public static TaxRegistrationResult Issued(string code, string office) => new(true, code, office, null);
    public static TaxRegistrationResult Failed(string error) => new(false, null, null, error);
}

public interface ITaxRegistrationGateway
{
    Task<TaxRegistrationResult> RegisterAsync(TaxRegistrationRequest request, CancellationToken ct);
}

/// <summary>Issues the code of a file waiting for it; the hosted worker and the tests call it.</summary>
public interface ITaxRegistrationProcessor
{
    /// <summary>Every AWAITING_TAX_CODE file approved at least <see cref="TaxRegistrationOptions.DelaySeconds"/> ago.</summary>
    Task<int> ProcessDueAsync(CancellationToken ct);

    /// <summary>True when the file was APPROVED, false when it went back to PENDING_APPROVAL (or was no longer waiting).</summary>
    Task<bool> ProcessAsync(long registrationId, CancellationToken ct);
}

public sealed class TaxRegistrationOptions
{
    public const string SectionName = "TaxRegistration";

    /// <summary>The simulated answer arrives this long after the approval.</summary>
    public int DelaySeconds { get; set; } = 20;

    public int PollSeconds { get; set; } = 15;

    public bool WorkerEnabled { get; set; } = true;

    /// <summary>The public site; the certificate's QR opens {LookupBaseUrl}/tra-cuu-ho-kinh-doanh/{code}.</summary>
    public string LookupBaseUrl { get; set; } = "https://www.streetbiz.id.vn";
}

public static class CertificateSources
{
    public const string Simulated = "SIMULATED";
    public const string External = "EXTERNAL";
}

/// <summary>RegistrationDocuments.kind.</summary>
public static class RegistrationDocumentKinds
{
    public const string Receipt = "RECEIPT";
    public const string SupplementNotice = "SUPPLEMENT_NOTICE";
    public const string Certificate = "CERTIFICATE";
    public const string TaxNotice = "TAX_NOTICE";

    public static string Label(string kind) => kind switch
    {
        Receipt => "Giấy tiếp nhận hồ sơ và hẹn trả kết quả",
        SupplementNotice => "Thông báo về việc sửa đổi, bổ sung hồ sơ",
        Certificate => "Giấy chứng nhận đăng ký hộ kinh doanh",
        TaxNotice => "Thông báo cơ quan thuế quản lý",
        _ => kind,
    };
}

/// <summary>Issues (renders, stores and records) the procedure's documents.</summary>
public interface IRegistrationOfficialDocuments
{
    Task IssueAsync(long registrationId, string kind, CancellationToken ct);
}

#region Vendor: the documents of their own registration
public sealed record RegistrationDocumentDto(
    long Id,
    string Kind,
    string KindLabel,
    string Format,
    string DocumentNumber,
    string FileName,
    int SizeBytes,
    DateTime CreatedAt);

public sealed record RegistrationDocumentFile(byte[] Content, string ContentType, string FileName);

public interface IRegistrationDocumentStore
{
    Task<IReadOnlyList<RegistrationDocumentDto>> ListAsync(long registrationId, CancellationToken ct);
    Task<RegistrationDocumentFile?> OpenAsync(long registrationId, long documentId, CancellationToken ct);
}

public sealed record ListVendorRegistrationDocumentsQuery(long RegistrationId) : IRequest<IReadOnlyList<RegistrationDocumentDto>>;

public sealed class ListVendorRegistrationDocumentsQueryHandler(IVendorContext vendors, IRegistrationDocumentStore store)
    : IRequestHandler<ListVendorRegistrationDocumentsQuery, IReadOnlyList<RegistrationDocumentDto>>
{
    public async Task<IReadOnlyList<RegistrationDocumentDto>> Handle(ListVendorRegistrationDocumentsQuery request, CancellationToken ct)
    {
        await vendors.RequireOwnedRegistrationAsync(request.RegistrationId, ct);
        return await store.ListAsync(request.RegistrationId, ct);
    }
}

public sealed record DownloadVendorRegistrationDocumentQuery(long RegistrationId, long DocumentId) : IRequest<RegistrationDocumentFile>;

public sealed class DownloadVendorRegistrationDocumentQueryHandler(IVendorContext vendors, IRegistrationDocumentStore store)
    : IRequestHandler<DownloadVendorRegistrationDocumentQuery, RegistrationDocumentFile>
{
    public async Task<RegistrationDocumentFile> Handle(DownloadVendorRegistrationDocumentQuery request, CancellationToken ct)
    {
        await vendors.RequireOwnedRegistrationAsync(request.RegistrationId, ct);
        return await store.OpenAsync(request.RegistrationId, request.DocumentId, ct)
            ?? throw new NotFoundException("Không tìm thấy văn bản.");
    }
}
#endregion

#region Public: what the certificate's QR shows
/// <summary>Only the code, the name, the business line, the ward and the status -- no personal data.</summary>
public sealed record PublicHouseholdDto(
    string HouseholdBusinessCode,
    string Name,
    string? BusinessLine,
    string Ward,
    string Status,
    string StatusLabel,
    bool Simulated);

public interface IPublicHouseholdLookup
{
    Task<PublicHouseholdDto?> FindAsync(string code, CancellationToken ct);
}

public sealed record GetPublicHouseholdQuery(string Code) : IRequest<PublicHouseholdDto>;

public sealed class GetPublicHouseholdQueryHandler(IPublicHouseholdLookup lookup)
    : IRequestHandler<GetPublicHouseholdQuery, PublicHouseholdDto>
{
    public async Task<PublicHouseholdDto> Handle(GetPublicHouseholdQuery request, CancellationToken ct)
    {
        var code = request.Code?.Trim().ToUpperInvariant() ?? "";
        if (code.Length is < 3 or > 30 || !code.All(char.IsLetterOrDigit))
        {
            throw new NotFoundException("Không tìm thấy hộ kinh doanh với mã số này.");
        }
        return await lookup.FindAsync(code, ct)
            ?? throw new NotFoundException("Không tìm thấy hộ kinh doanh với mã số này.");
    }
}
#endregion
