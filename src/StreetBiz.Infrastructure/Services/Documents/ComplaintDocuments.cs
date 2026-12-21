using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Features.SanctionComplaints;
using static StreetBiz.Infrastructure.Services.Documents.OfficialDocumentBuilder;

namespace StreetBiz.Infrastructure.Services.Documents;

/// <summary>
/// The papers of a complaint and of a revocation, filled from the record: the household's đơn khiếu nại
/// (Điều 8 Luật Khiếu nại), the thông báo thụ lý or the reason it was not accepted (Điều 27, 11), the
/// quyết định giải quyết khiếu nại lần đầu with what Điều 31 requires, the thông báo dự kiến thu hồi
/// and the quyết định thu hồi with its money settlement. Blanks left for the signer are dotted.
/// </summary>
public static class ComplaintDocuments
{
    /// <summary>
    /// What the complaint papers print. The complainant's identity paper (Mẫu số 01 Phụ lục TT 05/2021/TT-TTCP)
    /// and who accepted the complaint come from the record when known.
    /// </summary>
    public sealed record ComplaintForm(
        string WardName, ComplaintDto Complaint, string? VendorAddress, string? BusinessName,
        string? IdNumber = null, DateOnly? IdIssuedOn = null, string? IdIssuedPlace = null,
        string? AcceptorName = null, string? AcceptorTitle = null);

    /// <summary>What the revocation papers print; the officer who issued the notice signs it.</summary>
    public sealed record RevocationForm(
        string WardName, RevocationDto Revocation, string? VendorAddress, string? BusinessName,
        string? NoticerName = null, string? NoticerTitle = null);

    /// <summary>"ỦY BAN NHÂN DÂN PHƯỜNG HẢI CHÂU": the issuing body as NĐ 30/2020 names it.</summary>
    private static string Office(string wardName) => RentalContractDocumentGenerator.WardAuthority(wardName);

    /// <summary>"Chủ tịch Ủy ban nhân dân phường Hải Châu" for a title the record does not carry.</summary>
    private static string Chair(string wardName) => $"Chủ tịch {Office(wardName)}";

    private static string Day(DateTime utc) => BusinessCalendar.DateOf(utc).ToString("dd/MM/yyyy");

    private static string Money(decimal amount) =>
        $"{amount.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"))} đồng";

    private static string Or(string? value) => string.IsNullOrWhiteSpace(value) ? Dots : value;

    public static byte[] Application(ComplaintForm f)
    {
        var c = f.Complaint;
        return Build(body =>
        {
            body.Append(PetitionHeaderTable(""));
            body.Append(PlaceDateLine(c.SubmittedAt));
            body.Append(P("ĐƠN KHIẾU NẠI", bold: true, align: JustificationValues.Center, size: 28));
            body.Append(P($"Kính gửi: {Chair(f.WardName)}", align: JustificationValues.Center));
            body.Append(P(""));
            body.Append(P($"Họ và tên người khiếu nại: {Or(c.VendorName)}"));
            body.Append(P($"Số định danh cá nhân/CCCD: {Or(f.IdNumber)}"));
            body.Append(P($"Ngày cấp: {f.IdIssuedOn?.ToString("dd/MM/yyyy") ?? DateDots}\tNơi cấp: {Or(f.IdIssuedPlace)}"));
            body.Append(P($"Hộ kinh doanh: {Or(f.BusinessName)}"));
            body.Append(P($"Địa chỉ: {Or(f.VendorAddress)}"));
            body.Append(P($"Khiếu nại: {c.TargetTitle}, ngày {c.DecisionDate:dd/MM/yyyy}" +
                          (c.SlotCode is null ? "." : $", tại ô {c.SlotCode}.")));
            body.Append(P("Nội dung khiếu nại:", bold: true));
            foreach (var line in c.Content.Split('\n'))
            {
                body.Append(P(line.TrimEnd()));
            }

            body.Append(P($"Yêu cầu: {ComplaintOutcomes.Label(c.RequestedOutcome)}" +
                          (c.RequestedAmount is { } amount ? $", đề nghị mức phạt còn {Money(amount)}." : ".")));
            body.Append(P(c.Attachments.Count == 0
                ? "Tài liệu kèm theo: không có."
                : $"Tài liệu kèm theo: {c.Attachments.Count} tệp do người khiếu nại cung cấp (lưu trên hệ thống StreetBiz, chưa được xác minh)."));
            body.Append(P("Tôi cam đoan nội dung đơn là đúng sự thật và chịu trách nhiệm trước pháp luật về nội dung trình bày.", italic: true));
            body.Append(P(""));
            body.Append(SignatureGrid((null, new Signer("NGƯỜI KHIẾU NẠI",
                "(Đơn gửi qua tài khoản StreetBiz của người khiếu nại, Điều 8 Luật Khiếu nại)", c.VendorName))));
        });
    }

    public static byte[] Acceptance(ComplaintForm f)
    {
        var c = f.Complaint;
        var accepted = c.Status != SanctionComplaintStatuses.NotAccepted;
        return Build(body =>
        {
            body.Append(NationalHeaderTable(Office(f.WardName), $"Số: {c.ComplaintId}/TB-TLKN"));
            body.Append(PlaceDateLine(c.AcceptedAt ?? c.ResolvedAt));
            body.Append(P("THÔNG BÁO", bold: true, align: JustificationValues.Center, size: 28));
            body.Append(P(accepted ? "Về việc thụ lý giải quyết khiếu nại lần đầu" : "Về việc không thụ lý giải quyết khiếu nại",
                bold: true, align: JustificationValues.Center));
            body.Append(P("_____________", align: JustificationValues.Center));
            body.Append(P($"Kính gửi: Ông/Bà {Or(c.VendorName)}"));
            body.Append(P($"Ngày {Day(c.SubmittedAt)}, {Office(f.WardName)} nhận được đơn khiếu nại của Ông/Bà đối với {LowerFirst(c.TargetTitle)}."));
            if (accepted)
            {
                body.Append(P($"Căn cứ Điều 27 Luật Khiếu nại, đơn đủ điều kiện thụ lý. {Office(f.WardName)} thụ lý giải quyết khiếu nại "
                              + $"lần đầu từ ngày {(c.AcceptedAt is { } at ? Day(at) : DateDots)}."));
                body.Append(P($"Thời hạn giải quyết: đến hết ngày {c.ResolutionDueOn:dd/MM/yyyy}" +
                              (c.IsComplex ? " (vụ việc phức tạp, 45 ngày)." : " (30 ngày).")));
                body.Append(P("Ông/Bà có quyền trình bày, cung cấp thông tin, tài liệu, chứng cứ và tham gia đối thoại."));
            }
            else
            {
                body.Append(P($"Đơn không được thụ lý vì: {Or(c.AcceptanceNote)}"));
                body.Append(P("Ông/Bà có thể bổ sung hồ sơ và gửi lại đơn trong thời hiệu khiếu nại."));
            }

            body.Append(P(""));
            body.Append(SignatureGrid((new Signer("Nơi nhận:", "- Như trên; - Lưu: VT."),
                new Signer((f.AcceptorTitle ?? Chair(f.WardName)).ToUpperInvariant(), "(Ký, ghi rõ họ tên, đóng dấu)", f.AcceptorName))));
        });
    }

    public static byte[] Resolution(ComplaintForm f)
    {
        var c = f.Complaint;
        return Build(body =>
        {
            body.Append(NationalHeaderTable(Office(f.WardName), $"Số: {c.ResolutionDecisionNumber}"));
            body.Append(PlaceDateLine(c.ResolvedAt));
            body.Append(P("QUYẾT ĐỊNH", bold: true, align: JustificationValues.Center, size: 28));
            body.Append(P($"Về việc giải quyết khiếu nại của Ông/Bà {Or(c.VendorName)} (lần đầu)", bold: true, align: JustificationValues.Center));
            body.Append(P("_____________", align: JustificationValues.Center));
            body.Append(P($"{(c.ResolverTitle ?? Chair(f.WardName)).ToUpperInvariant()}", bold: true, align: JustificationValues.Center));
            body.Append(P("Căn cứ Luật Tổ chức chính quyền địa phương ngày 16 tháng 6 năm 2025;"));
            body.Append(P("Căn cứ Luật Khiếu nại ngày 11 tháng 11 năm 2011, đã được sửa đổi, bổ sung;"));
            body.Append(P("Căn cứ Luật Xử lý vi phạm hành chính ngày 20 tháng 6 năm 2012, đã được sửa đổi, bổ sung;"));
            body.Append(P($"Xét đơn khiếu nại ngày {Day(c.SubmittedAt)} của Ông/Bà {Or(c.VendorName)}, địa chỉ {Or(f.VendorAddress)},"));
            body.Append(P("I. NỘI DUNG KHIẾU NẠI", bold: true));
            body.Append(P($"Khiếu nại {LowerFirst(c.TargetTitle)}. Yêu cầu: {ComplaintOutcomes.Label(c.RequestedOutcome)}."));
            body.Append(P(c.Content));
            body.Append(P("II. KẾT QUẢ XÁC MINH, ĐỐI THOẠI VÀ KẾT LUẬN", bold: true));
            if (c.DialogueAt is { } dialogue)
            {
                body.Append(P($"Ngày {Day(dialogue)} đã tổ chức đối thoại: {c.DialogueMinutes}"));
            }

            body.Append(P(Or(c.ResolutionSummary)));
            body.Append(P("QUYẾT ĐỊNH:", bold: true, align: JustificationValues.Center));
            body.Append(P("Điều 1. " + c.Outcome switch
            {
                ComplaintOutcomes.Annulled => $"Hủy {LowerFirst(c.TargetTitle)}."
                    + (c.TargetType == ComplaintTargets.Penalty ? " Số tiền phạt đã nộp (nếu có) được hoàn trả qua Kho bạc Nhà nước." : ""),
                ComplaintOutcomes.Amended => $"Sửa {LowerFirst(c.TargetTitle)}: số tiền phạt là {Money(c.AmendedAmount ?? 0)}."
                    + " Phần chênh lệch đã nộp (nếu có) được hoàn trả qua Kho bạc Nhà nước.",
                _ => $"Giữ nguyên {LowerFirst(c.TargetTitle)}. Khiếu nại của Ông/Bà là không có cơ sở.",
            }));
            body.Append(P($"Điều 2. Trong thời hạn {ComplaintDeadlines.SecondComplaintDays} ngày kể từ ngày nhận được Quyết định này, nếu không đồng ý, "
                          + "Ông/Bà có quyền khiếu nại đến Chủ tịch UBND thành phố hoặc khởi kiện vụ án hành chính tại Tòa án theo quy định."));
            body.Append(P("Điều 3. Quyết định có hiệu lực kể từ ngày ký. Người khiếu nại và các cơ quan, cá nhân liên quan chịu trách nhiệm thi hành."));
            body.Append(P(""));
            body.Append(SignatureGrid((new Signer("Nơi nhận:", "- Người khiếu nại; - Lưu: VT."),
                new Signer((c.ResolverTitle ?? Chair(f.WardName)).ToUpperInvariant(), "(Ký, ghi rõ họ tên, đóng dấu)", c.ResolverName))));
        });
    }

    public static byte[] RevocationNotice(RevocationForm f)
    {
        var r = f.Revocation;
        return Build(body =>
        {
            body.Append(NationalHeaderTable(Office(f.WardName), $"Số: {r.RevocationId}/TB-DKTH"));
            body.Append(PlaceDateLine(r.NoticedAt));
            body.Append(P("THÔNG BÁO", bold: true, align: JustificationValues.Center, size: 28));
            body.Append(P("Về việc dự kiến thu hồi quyền sử dụng tạm thời một phần vỉa hè", bold: true, align: JustificationValues.Center));
            body.Append(P("_____________", align: JustificationValues.Center));
            body.Append(P($"Kính gửi: Ông/Bà {Or(r.VendorName)}, hộ kinh doanh {Or(f.BusinessName)}"));
            body.Append(P($"{Office(f.WardName)} dự kiến thu hồi giấy phép sử dụng ô {Or(r.SlotCode)} (hợp đồng số {r.ContractId})."));
            body.Append(P($"Loại thu hồi: {r.KindLabel}."));
            body.Append(P($"Sự việc, hành vi: {r.Grounds}"));
            body.Append(P($"Căn cứ: {r.LegalBasis.Trim().TrimEnd('.', ';')}."));
            body.Append(P("Tiền dự kiến quyết toán khi thu hồi:", bold: true));
            AppendSettlement(body, r.Settlement);
            body.Append(P($"Ông/Bà có quyền giải trình {(r.ExplanationMethod == RevocationTerms.Direct ? "trực tiếp" : "bằng văn bản")} "
                          + $"đến hết ngày {r.ExplanationDueOn:dd/MM/yyyy} (trên ứng dụng StreetBiz hoặc tại UBND phường). "
                          + "Quá thời hạn trên, phường xem xét quyết định trên cơ sở hồ sơ hiện có."));
            body.Append(P(""));
            body.Append(SignatureGrid((new Signer("Nơi nhận:", "- Như trên; - Lưu: VT."),
                new Signer($"TM. {Office(f.WardName).ToUpperInvariant()}",
                    (f.NoticerTitle ?? "Chủ tịch") + " (Ký, ghi rõ họ tên, đóng dấu)", f.NoticerName))));
        });
    }

    public static byte[] RevocationDecision(RevocationForm f)
    {
        var r = f.Revocation;
        return Build(body =>
        {
            body.Append(NationalHeaderTable(Office(f.WardName), $"Số: {r.DecisionNumber}"));
            body.Append(PlaceDateLine(r.DecidedAt));
            body.Append(P("QUYẾT ĐỊNH", bold: true, align: JustificationValues.Center, size: 28));
            body.Append(P("Về việc thu hồi giấy phép sử dụng tạm thời một phần vỉa hè", bold: true, align: JustificationValues.Center));
            body.Append(P("_____________", align: JustificationValues.Center));
            body.Append(P($"{(r.SignerTitle ?? Chair(f.WardName)).ToUpperInvariant()}", bold: true, align: JustificationValues.Center));
            body.Append(P("Căn cứ Luật Tổ chức chính quyền địa phương ngày 16 tháng 6 năm 2025;"));
            body.Append(P("Căn cứ Nghị định số 165/2024/NĐ-CP ngày 26/12/2024 của Chính phủ, đã được sửa đổi, bổ sung;"));
            body.Append(P($"Căn cứ {r.LegalBasis.Trim().TrimEnd('.', ';')};"));
            body.Append(P($"Xét Thông báo dự kiến thu hồi ngày {Day(r.NoticedAt)} và "
                          + (r.ExplanationText is null ? "việc hộ kinh doanh không giải trình trong thời hạn;" : $"giải trình ngày {Day(r.ExplainedAt!.Value)} của hộ kinh doanh;")));
            if (r.UrgentReason is { } urgent)
            {
                body.Append(P($"Xét tính cấp bách: {urgent};"));
            }

            body.Append(P("QUYẾT ĐỊNH:", bold: true, align: JustificationValues.Center));
            body.Append(P($"Điều 1. Thu hồi giấy phép sử dụng ô {Or(r.SlotCode)} của Ông/Bà {Or(r.VendorName)} kể từ ngày {r.EffectiveOn:dd/MM/yyyy}. "
                          + $"Lý do: {r.KindLabel.ToLowerInvariant()}. {r.Grounds}"));
            body.Append(P($"Ý kiến về giải trình và lý do quyết định: {Or(r.DecisionReasoning)}"));
            body.Append(P($"Điều 2. Hộ kinh doanh bàn giao lại mặt bằng ô trước hết ngày {r.HandoverDueOn:dd/MM/yyyy}. Tiền được quyết toán như sau:"));
            AppendSettlement(body, r.Settlement);
            body.Append(P("Điều 3. Trong thời hạn 90 ngày kể từ ngày nhận được Quyết định này, Ông/Bà có quyền khiếu nại đến Chủ tịch UBND phường "
                          + "(lần đầu), sau đó đến Chủ tịch UBND thành phố (lần hai), hoặc khởi kiện vụ án hành chính tại Tòa án."));
            body.Append(P(""));
            body.Append(SignatureGrid((new Signer("Nơi nhận:", "- Hộ kinh doanh; - Lưu: VT."),
                new Signer((r.SignerTitle ?? Chair(f.WardName)).ToUpperInvariant(), "(Ký, ghi rõ họ tên, đóng dấu)", r.SignerName))));
        });
    }

    private static void AppendSettlement(Body body, RevocationSettlementDto s)
    {
        body.Append(GridTable(["Khoản", "Số tiền", "Ghi chú"],
        [
            ["Tiền thuê được hoàn", Money(s.RentRefund), s.UnusedDays > 0 ? $"Kỳ đang dùng còn {s.UnusedDays} ngày" : ""],
            ["Tiền đặt cọc đã nộp", Money(s.DepositPaid), ""],
            ["Phí đã đến kỳ còn nợ (trừ vào cọc)", Money(s.OutstandingFees), "Không trừ tiền phạt vào cọc"],
            ["Tiền cọc dự kiến hoàn", Money(s.DepositRefundEstimate),
                s.DepositRefundDueOn is { } due ? $"Hoàn trước ngày {due:dd/MM/yyyy}" : ""],
        ]));
        foreach (var note in s.Notes)
        {
            body.Append(P($"- {note}", italic: true));
        }
    }

    private static string LowerFirst(string text) =>
        string.IsNullOrEmpty(text) ? text : char.ToLowerInvariant(text[0]) + text[1..];

    private static byte[] Build(Action<Body> fill)
    {
        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var mainPart = doc.AddMainDocumentPart();
            mainPart.Document = new Document();
            var body = mainPart.Document.AppendChild(new Body());
            fill(body);
            ApplyOfficialFormat(mainPart, body);
        }

        return stream.ToArray();
    }
}
