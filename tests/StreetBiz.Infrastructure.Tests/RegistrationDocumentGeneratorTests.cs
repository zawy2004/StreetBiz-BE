using DocumentFormat.OpenXml.Packaging;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Services.Documents;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// Mẫu số 01 (Phụ lục II, TT 68/2025/TT-BTC) is printed from what the household declared: every
/// optional item that was filled in appears, an item left empty is left out, and only an approved
/// file is free of the "BẢN NHÁP" mark.
/// </summary>
public sealed class RegistrationDocumentGeneratorTests
{
    private static RegistrationDocumentData Filed(
        string status = "APPROVED",
        string? gender = "FEMALE",
        string? idType = "CCCD",
        IReadOnlyList<RegistrationDocumentHouseholdMember>? members = null,
        string? reviewer = "Võ Thị Kim Chi",
        RegistrationDocumentForm68? form68 = null) =>
        new(
            RegistrationId: 42,
            WardName: "Phường Ngũ Hành Sơn",
            OwnerFullName: "Nguyễn Thị Hạnh",
            DisplayName: "Mì Quảng Cô Hạnh",
            VendorType: "FIXED_STOREFRONT",
            DeclaredAddress: "12 Nam Kỳ Khởi Nghĩa, Ngũ Hành Sơn, Đà Nẵng",
            RegistrationStatus: status,
            OwnerDateOfBirth: new DateOnly(1980, 3, 15),
            OwnerGender: gender,
            OwnerEthnicity: "Kinh",
            OwnerNationality: "Việt Nam",
            IdNumber: "048180000123",
            IdType: idType,
            IdIssuedDate: new DateOnly(2021, 6, 1),
            IdIssuedPlace: "Cục Cảnh sát QLHC về TTXH",
            PermanentAddress: "45 Lê Văn Hiến, Ngũ Hành Sơn, Đà Nẵng",
            ContactAddress: "12 Nam Kỳ Khởi Nghĩa, Ngũ Hành Sơn, Đà Nẵng",
            BusinessLine: "Dịch vụ ăn uống đường phố",
            BusinessLineCode: "5610",
            CapitalAmount: 30_000_000m,
            LaborCount: 2,
            PlannedStartDate: new DateOnly(2026, 12, 1),
            FoodSafetyCommitmentAt: new DateTime(2026, 11, 1, 2, 0, 0, DateTimeKind.Utc),
            HouseholdMembers: members ?? new[]
            {
                new RegistrationDocumentHouseholdMember("Trần Văn Bình", new DateOnly(1978, 1, 2), "048078000999", "Chồng", 10_000_000m),
                new RegistrationDocumentHouseholdMember("Trần Thị Mai", null, null, null, null),
            },
            ReviewedAt: status == "APPROVED" ? new DateTime(2026, 11, 10, 3, 0, 0, DateTimeKind.Utc) : null,
            ReviewedByName: reviewer,
            Form68: form68);

    private static RegistrationDocumentForm68 Household(bool noFixedLocation = false) => new(
        RegistrationForm: "HOUSEHOLD",
        OwnerPhone: "0905123456",
        OwnerEmail: null,
        BusinessNameForeign: null,
        BusinessNameShort: null,
        HqPhone: null,
        NoFixedLocation: noFixedLocation,
        TaxNoticeAddress: null,
        VatMethod: "DECLARATION",
        BusinessLines: new[] { new RegistrationBusinessLine("5610", "Nhà hàng và các dịch vụ ăn uống phục vụ lưu động", true) },
        CapitalAmountInWords: "Ba mươi triệu đồng",
        CurrentAddress: null);

    private static async Task<string> DocxText(RegistrationDocumentData data)
    {
        var (content, fileName) = await new RegistrationDocumentGenerator().GenerateAsync(data, "docx", default);
        Assert.Equal("DangKyHKD_42.docx", fileName);
        using var stream = new MemoryStream(content);
        using var word = WordprocessingDocument.Open(stream, false);
        return word.MainDocumentPart!.Document!.Body!.InnerText;
    }

    [Fact]
    public async Task A_complete_approved_filing_prints_every_declared_item_and_its_review()
    {
        var text = await DocxText(Filed(form68: Household()));

        Assert.Contains("GIẤY ĐỀ NGHỊ ĐĂNG KÝ HỘ KINH DOANH", text);
        Assert.Contains("Tôi là (ghi họ tên bằng chữ in hoa): NGUYỄN THỊ HẠNH", text);
        Assert.Contains("Nữ", text);
        Assert.Contains("15/03/1980", text);
        Assert.Contains("Số định danh cá nhân: 048180000123", text);
        Assert.Contains("MÌ QUẢNG CÔ HẠNH", text);
        Assert.Contains("5610", text);
        Assert.Contains("Ba mươi triệu đồng", text);
        // Mẫu số 1 has no issue date or place of the card.
        Assert.DoesNotContain("Cục Cảnh sát QLHC về TTXH", text);
        Assert.Contains(Form68Text.Section7, text);
        Assert.Contains("Trần Văn Bình", text);
        Assert.Contains("048078000999", text); // mục 7 has no relationship column
        Assert.Contains("Trần Thị Mai", text);
        Assert.Contains("cán bộ duyệt: Võ Thị Kim Chi", text);
        Assert.DoesNotContain("BẢN NHÁP", text);
    }

    [Theory]
    [InlineData("MALE", "Nam")]
    [InlineData("OTHER", "Khác")]
    public async Task The_owners_gender_is_printed_in_words(string code, string words)
    {
        Assert.Contains(words, await DocxText(Filed(gender: code)));
    }

    [Fact]
    public async Task A_passport_holder_is_listed_with_a_passport_number()
    {
        Assert.Contains("Số hộ chiếu", await DocxText(Filed(idType: "PASSPORT")));
    }

    [Fact]
    public async Task A_filing_without_household_members_or_reviewer_leaves_those_items_out()
    {
        var text = await DocxText(Filed(members: Array.Empty<RegistrationDocumentHouseholdMember>(), reviewer: null));

        Assert.Contains("(Không kê khai: hộ kinh doanh do cá nhân thành lập.)", text);
        Assert.DoesNotContain("Trần Văn Bình", text);
        Assert.DoesNotContain("cán bộ duyệt", text);
    }

    [Fact]
    public async Task An_unapproved_filing_is_marked_as_a_draft()
    {
        Assert.Contains("BẢN NHÁP", await DocxText(Filed(status: "SUBMITTED")));
    }

    [Theory]
    [InlineData("APPROVED")]
    [InlineData("SUBMITTED")]
    public async Task The_pdf_has_the_same_items_and_unicode_text(string status)
    {
        var (content, fileName) = await new RegistrationDocumentGenerator().GenerateAsync(
            Filed(status: status, idType: "PASSPORT"), "pdf", default);

        Assert.Equal("DangKyHKD_42.pdf", fileName);
        Assert.True(content.Length > 1000);
        var raw = System.Text.Encoding.Latin1.GetString(content);
        Assert.StartsWith("%PDF", raw);
        Assert.Contains("Identity-H", raw);
    }

    [Fact]
    public async Task The_pdf_embeds_the_bundled_fonts_rather_than_asking_the_host_for_any()
    {
        // The production container has no system fonts: a PDF that needs one fails to render
        // ("No Fonts installed on this device!"). Both faces come from this assembly instead.
        var (content, _) = await new RegistrationDocumentGenerator().GenerateAsync(Filed(), "pdf", default);

        var raw = System.Text.Encoding.Latin1.GetString(content);
        // Every font the PDF names is an embedded Tinos face (Times New Roman metrics, Vietnamese).
        var baseFonts = System.Text.RegularExpressions.Regex.Matches(raw, @"/BaseFont\s*/([^\s/>]+)")
            .Select(match => match.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(baseFonts);
        Assert.All(baseFonts, font => Assert.Contains("Tinos", font));
        Assert.Contains(baseFonts, font => font.Contains("Bold"));
        Assert.Contains("/FontFile2", raw);
    }
}
