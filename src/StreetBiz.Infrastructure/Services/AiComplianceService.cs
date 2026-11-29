using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using StreetBiz.Application.Common.Geo;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.AiAssistance;
using StreetBiz.Application.Features.WardCompliance;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// AI Compliance Service combining:
/// 1. Google Gemini (Multimodal Vision): OCR for Vietnamese CCCD and sidewalk encroachment detection.
/// 2. Groq LLM (Ultra-fast Llama 3.3): Legal citation classification, penalty drafting, and vendor assistant.
/// </summary>
public sealed class AiComplianceService : IAiComplianceService
{
    private const int LowConfidenceThreshold = 85;

    private const int MinUsableProposalPhotoBytes = 2048;

    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AiComplianceService> _logger;
    private readonly IFileStorage? _fileStorage;
    private readonly GeminiVisionClient _geminiVision;
    private readonly ApiKeyPool _groqKeyPool;
    private readonly ApiKeyPool _geminiKeyPool;

    public AiComplianceService(
        HttpClient httpClient,
        IConfiguration configuration,
        ILogger<AiComplianceService> logger,
        AiKeyPools keyPools,
        GeminiVisionClient geminiVision,
        IFileStorage? fileStorage = null)
    {
        _httpClient = httpClient;
        _configuration = configuration;
        _logger = logger;
        _fileStorage = fileStorage;
        _geminiVision = geminiVision;

        // keyPools is a Singleton (see AiKeyPools' remarks) so the round-robin counter
        // survives across requests -- this service itself is Transient (AddHttpClient).
        _groqKeyPool = keyPools.Groq;
        _geminiKeyPool = keyPools.Gemini;
    }

    #region Hybrid KYC: FPT.AI (Primary) + Gemini Vision (Fallback)
    private async Task<(bool Success, AiIdExtractionResult? Result)> CallFptAiIdRecognitionAsync(
        byte[] imageBytes, string mimeType, CancellationToken ct)
    {
        var fptApiKey = _configuration["AiCompliance:FptAi:ApiKey"]?.Trim();
        if (string.IsNullOrWhiteSpace(fptApiKey))
        {
            return (false, null);
        }

        var apiUrl = _configuration["AiCompliance:FptAi:ApiUrl"]?.Trim();
        if (string.IsNullOrWhiteSpace(apiUrl))
        {
            apiUrl = "https://api.fpt.ai/vision/idr/vnm";
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, apiUrl);
            request.Headers.Add("api-key", fptApiKey);

            using var content = new MultipartFormDataContent();
            var imageContent = new ByteArrayContent(imageBytes);
            imageContent.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
            content.Add(imageContent, "image", "id_card.jpg");
            request.Content = content;

            var response = await _httpClient.SendAsync(request, ct);
            var responseBody = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "FPT.AI ID Recognition HTTP call failed with code {StatusCode}: {Error}. Falling back to Gemini Vision...",
                    response.StatusCode,
                    ProviderLogText.ErrorSummary(responseBody));
                return (false, null);
            }

            var doc = JsonNode.Parse(responseBody);
            var errorCode = doc?["errorCode"]?.GetValue<int?>() ?? -1;
            if (errorCode != 0)
            {
                var errorMsg = doc?["errorMessage"]?.GetValue<string?>() ?? "Unknown FPT error";
                _logger.LogWarning(
                    "FPT.AI ID Recognition returned errorCode {ErrorCode}: {ErrorMessage}. Falling back to Gemini Vision...",
                    errorCode,
                    errorMsg);
                return (false, null);
            }

            var dataArr = doc?["data"]?.AsArray();
            if (dataArr == null || dataArr.Count == 0)
            {
                _logger.LogWarning("FPT.AI ID Recognition returned empty data. Falling back to Gemini Vision...");
                return (false, null);
            }

            var item = dataArr[0];
            var idNumber = item?["id"]?.GetValue<string?>();
            var fullName = item?["name"]?.GetValue<string?>();
            var address = item?["address"]?.GetValue<string?>();

            // Calculate confidence from prob fields if available
            var idProb = double.TryParse(item?["id_prob"]?.GetValue<string?>(), out var ip) ? ip : 95.0;
            var nameProb = double.TryParse(item?["name_prob"]?.GetValue<string?>(), out var np) ? np : 95.0;
            var addrProb = double.TryParse(item?["address_prob"]?.GetValue<string?>(), out var ap) ? ap : 90.0;
            var confidence = (int)Math.Round((idProb + nameProb + addrProb) / 3.0);

            // The ID number, name and address are personal data: only the outcome is logged.
            _logger.LogInformation("FPT.AI ID Recognition succeeded (Confidence: {Confidence}%).", confidence);

            return (true, new AiIdExtractionResult(
                idNumber,
                fullName,
                address,
                confidence,
                IsAiGenerated: true,
                Source: "FPT.AI",
                TamperingAlert: null));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Exception calling FPT.AI ID Recognition API. Falling back to Gemini Vision...");
            return (false, null);
        }
    }

    public async Task<AiIdExtractionResult> ExtractIdDocumentAsync(
        IReadOnlyList<WardEvidenceDto> evidence,
        CancellationToken ct)
    {
        // The card's front carries the number, name and address. Older registrations may hold more than
        // one front (replaced photos were once kept), so take the newest rather than the first.
        var idPhoto = evidence
                .Where(e => e.Type == EvidenceTypes.IdentityDocument)
                .OrderByDescending(e => e.EvidenceId)
                .FirstOrDefault()
            ?? evidence.OrderByDescending(e => e.EvidenceId).FirstOrDefault(e =>
                e.Type.Contains("ID", StringComparison.OrdinalIgnoreCase) ||
                e.Type.Contains("CCCD", StringComparison.OrdinalIgnoreCase))
            ?? evidence.FirstOrDefault();

        if (idPhoto is null)
        {
            return new AiIdExtractionResult(null, null, null, 0, IsAiGenerated: false);
        }

        var image = await TryFetchImageAsync(idPhoto.FileUrl, ct);
        if (image is null)
        {
            _logger.LogWarning("Could not fetch evidence image {Url} for OCR extraction.", idPhoto.FileUrl);
            return new AiIdExtractionResult(null, null, null, 0, IsAiGenerated: false);
        }

        // 1. Primary: Try FPT.AI ID Recognition
        var (fptSuccess, fptResult) = await CallFptAiIdRecognitionAsync(image.Value.Bytes, image.Value.MimeType, ct);
        if (fptSuccess && fptResult != null)
        {
            return fptResult;
        }

        // 2. Secondary: Fallback to Gemini Vision with Master Prompt
        _logger.LogInformation("Using Gemini Vision (3-key pool) for CCCD extraction and anti-fraud analysis...");

        const string prompt = """
            Bạn là Chuyên gia Giám định Kỹ thuật số & Thị giác Máy tính cấp cao của Hệ thống Quản lý Vỉa hè Đô thị StreetBiz (Việt Nam).
            Nhiệm vụ của bạn là thẩm định tính xác thực của ảnh Căn cước công dân (CCCD/CMND) và bóc tách dữ liệu phục vụ xét duyệt hồ sơ đăng ký kinh doanh vỉa hè.

            HÃY THỰC HIỆN ĐẦY ĐỦ 3 BƯỚC THẨM ĐỊNH SAU ĐÂY:

            BƯỚC 1: BÓC TÁCH DỮ LIỆU ĐỊNH DANH (OCR TRÍCH XUẤT NGUYÊN BẢN)
            Chỉ ghi nhận thông tin đọc được trực tiếp trên ảnh, tuyệt đối không suy đoán:
            - idNumber: Số CCCD. Quy chuẩn bắt buộc: Phải gồm đúng 12 chữ số liên tiếp. Nếu ảnh mờ, mất góc, không đủ 12 chữ số -> gán giá trị null.
            - fullName: Họ và tên đầy đủ in hoa trên thẻ (ví dụ: "NGUYỄN VĂN AN").
            - address: Nơi thường trú ghi trên thẻ (đầy đủ số nhà, đường, phường/xã, quận/huyện, tỉnh/thành phố).
            - dob: Ngày tháng năm sinh (định dạng DD/MM/YYYY nếu đọc được, ngược lại null).

            BƯỚC 2: KIỂM TRA TÍNH TOÀN VẸN & PHÒNG CHỐNG GIAN LẬN (ANTI-FRAUD & INTEGRITY CHECK)
            Quan sát kỹ toàn bộ bức ảnh và phát hiện các dấu hiệu vi phạm sau:
            1. Recaptured Screen (Chụp lại từ màn hình): Có sọc nhiễu moiré, ánh sáng phản chiếu bóng đèn trên kính màn hình, viền khung vi tính/điện thoại hay không?
            2. Photocopy / Bản in lại: Ảnh đen trắng, mất màu tem quốc huy/hoa văn phôi thẻ chuẩn của Bộ Công an hay không?
            3. Cắt ghép / Can thiệp đồ họa: Các dòng chữ có bị lệch font, mờ nhòe bất thường so với nền thẻ, hoặc có dấu hiệu photoshop/chắp vá ảnh hay không?
            4. Chất lượng ảnh: Ảnh có bị lóa đèn flash ngay cụm số định danh hoặc bị che khuất ngón tay hay không?

            BƯỚC 3: TÍNH TOÁN ĐIỂM TIN CẬY (confidencePercent: 0 - 100)
            - Mặc định ảnh rõ nét, hợp lệ: 100 điểm.
            - Trừ 20 điểm: Nếu ảnh hơi mờ hoặc góc chụp hơi nghiêng nhưng vẫn đọc được thông tin.
            - Trừ 40 điểm: Nếu phát hiện dấu hiệu chụp lại màn hình (recaptured screen) hoặc bản in photocopy.
            - Trừ 50 điểm: Nếu số CCCD bị mờ, lóa sáng hoặc không đủ 12 chữ số.
            - Nếu nghi ngờ giả mạo nghiêm trọng: confidencePercent < 50.

            QUY CÁCH ĐẦU RA (BẮT BUỘC):
            Chỉ trả về DUY NHẤT một chuỗi JSON hợp lệ, không dùng markdown ```json, không giải thích gì thêm:
            {
              "idNumber": "chuỗi 12 chữ số hoặc null",
              "fullName": "họ tên in hoa hoặc null",
              "address": "địa chỉ thường trú hoặc null",
              "dob": "DD/MM/YYYY hoặc null",
              "confidencePercent": 0-100,
              "tamperingAlert": "mô tả ngắn gọn nghi vấn nếu có (ví dụ: 'Nghi vấn chụp lại từ màn hình điện thoại', 'Ảnh bị lóa sáng che mất số định danh'), nếu ảnh tốt thì để null"
            }
            """;

        var (success, json) = await CallGeminiVisionAsync(prompt, image.Value.Bytes, image.Value.MimeType, ct);
        if (success && !string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var doc = JsonNode.Parse(json);
                if (doc != null)
                {
                    var idNumber = doc["idNumber"]?.GetValue<string?>();
                    var fullName = doc["fullName"]?.GetValue<string?>();
                    var address = doc["address"]?.GetValue<string?>();
                    var confidence = doc["confidencePercent"]?.GetValue<int>() ?? 0;
                    var tamperingAlert = doc["tamperingAlert"]?.GetValue<string?>();

                    return new AiIdExtractionResult(
                        idNumber,
                        fullName,
                        address,
                        confidence,
                        IsAiGenerated: true,
                        Source: "Gemini Vision",
                        TamperingAlert: tamperingAlert);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to parse Gemini Vision response for ExtractIdDocumentAsync.");
            }
        }

        return new AiIdExtractionResult(null, null, null, 0, IsAiGenerated: false);
    }

    public Task<AiDocumentCheckResult> CompareDeclaredProfileAsync(
        string declaredName,
        string? declaredIdNumber,
        string declaredAddress,
        AiIdExtractionResult extraction,
        CancellationToken ct)
    {
        if (!extraction.IsAiGenerated || string.IsNullOrWhiteSpace(extraction.IdNumber))
        {
            return Task.FromResult(new AiDocumentCheckResult(
                MatchPercentage: 0,
                IsMatch: false,
                NeedsManualVerification: true,
                Summary: "[Hệ thống — chưa xác minh bằng AI] Không trích xuất được dữ liệu từ ảnh CCCD. Cán bộ cần đối chiếu thủ công.",
                Discrepancies: new[] { "Không có kết quả OCR để đối chiếu." },
                IsAiGenerated: false));
        }

        var discrepancies = new List<string>();
        var points = 100;

        var nameMatches = !string.IsNullOrWhiteSpace(extraction.FullName)
            && NormalizeForCompare(extraction.FullName).Contains(NormalizeForCompare(declaredName));
        if (!nameMatches)
        {
            discrepancies.Add($"Họ tên trên CCCD ('{extraction.FullName}') không khớp tên khai báo ('{declaredName}').");
            points -= 40;
        }

        var idPlausible = extraction.IdNumber.Length == 12 && extraction.IdNumber.All(char.IsDigit);
        if (!idPlausible)
        {
            discrepancies.Add($"Số CCCD trích xuất ('{extraction.IdNumber}') không đúng định dạng 12 chữ số.");
            points -= 30;
        }

        // The number the vendor typed must be the number on the card. Spaces and dashes are typing habits,
        // not differences, so only the digits are compared; a declaration left empty is nothing to compare.
        var declaredDigits = DigitsOnly(declaredIdNumber);
        if (declaredDigits.Length > 0 && declaredDigits != DigitsOnly(extraction.IdNumber))
        {
            discrepancies.Add($"Số CCCD khai báo ('{declaredIdNumber}') khác số CCCD trên ảnh ('{extraction.IdNumber}').");
            points -= 40;
        }

        if (!string.IsNullOrWhiteSpace(extraction.TamperingAlert))
        {
            discrepancies.Add($"Cảnh báo thị giác: {extraction.TamperingAlert}");
            points -= 25;
        }

        if (extraction.ConfidencePercent < LowConfidenceThreshold)
        {
            discrepancies.Add($"Độ tin cậy trích xuất thấp ({extraction.ConfidencePercent}%) — cần cán bộ xác minh lại bằng mắt thường.");
        }

        var matchScore = Math.Clamp(points, 0, 100);
        var needsManual = extraction.ConfidencePercent < LowConfidenceThreshold || matchScore < LowConfidenceThreshold || !string.IsNullOrWhiteSpace(extraction.TamperingAlert);

        var sourceTag = extraction.Source switch
        {
            "FPT.AI" => "[AI - FPT.AI]",
            "Gemini Vision" => "[AI - Gemini Vision]",
            _ => "[AI]"
        };

        var summary = discrepancies.Count == 0
            ? $"{sourceTag} Đã trích xuất và đối chiếu CCCD thành công (độ tin cậy {extraction.ConfidencePercent}%). Số CCCD: {extraction.IdNumber}, khớp {matchScore}% với thông tin khai báo."
            : $"{sourceTag} Phát hiện sai lệch khi đối chiếu CCCD (độ khớp {matchScore}%).";

        return Task.FromResult(new AiDocumentCheckResult(
            matchScore, matchScore >= LowConfidenceThreshold && string.IsNullOrWhiteSpace(extraction.TamperingAlert), needsManual, summary, discrepancies, IsAiGenerated: true));
    }

    private static string DigitsOnly(string? value) =>
        new((value ?? string.Empty).Where(char.IsDigit).ToArray());
    #endregion

    #region Gemini Vision: Encroachment Analysis
    public async Task<AiEncroachmentResult> AnalyzeInspectionPhotoAsync(
        string photoUrl,
        double? slotWidth,
        double? slotLength,
        CancellationToken ct)
    {
        var image = await TryFetchImageAsync(photoUrl, ct);
        if (image is null)
        {
            _logger.LogWarning("Could not fetch inspection photo {Url} for AI Vision analysis.", photoUrl);
            return FallbackEncroachment();
        }

        var prompt = $@"
            Bạn là trợ lý thị giác đô thị kiểm tra trật tự vỉa hè tại Việt Nam.
            Căn cứ Luật Đường bộ 2024 và Nghị định 165/2024/NĐ-CP: hoạt động kinh doanh trên vỉa hè
            phải nằm trong phạm vi ô được cấp phép và chừa lối đi bộ thông thoáng tối thiểu 1.5m.
            Kích thước ô cấp phép: {slotWidth ?? 2}m (rộng) x {slotLength ?? 3}m (dài).

            Quan sát ảnh đính kèm và trả về ĐÚNG định dạng JSON sau (không kèm markdown):
            {{
              ""detectedEncroachment"": true hoặc false,
              ""encroachmentDistanceCm"": số ước tính (0 nếu không lấn),
              ""analysis"": ""mô tả ngắn gọn tiếng Việt những gì quan sát được trong ảnh"",
              ""visualCues"": [""dấu hiệu cụ thể quan sát được trong ảnh""]
            }}";

        var (success, json) = await CallGeminiVisionAsync(prompt, image.Value.Bytes, image.Value.MimeType, ct);
        if (success && !string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var doc = JsonNode.Parse(json);
                if (doc != null)
                {
                    var detected = doc["detectedEncroachment"]?.GetValue<bool>() ?? false;
                    var distance = doc["encroachmentDistanceCm"]?.GetValue<double>() ?? 0;
                    var analysis = doc["analysis"]?.GetValue<string>() ?? "Không có mô tả.";
                    var visualCues = doc["visualCues"]?.AsArray()
                        .Select(x => x?.ToString() ?? "")
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .ToList() ?? new List<string>();

                    return new AiEncroachmentResult(detected, distance, $"[AI] {analysis}", visualCues, IsAiGenerated: true);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to parse Gemini Vision response for AnalyzeInspectionPhotoAsync.");
            }
        }

        return FallbackEncroachment();
    }
    #endregion

    #region Gemini Vision: Proposed-Slot Feasibility (AIC-04)
    public async Task<AiProposalAssessment> AssessProposalSiteAsync(AiProposalSiteInput input, CancellationToken ct)
    {
        var images = new List<(byte[] Bytes, string MimeType)>();
        var usedSatellite = false;
        var usedPhoto = false;

        // Fetching a crop nobody will look at (no key configured at all) is a wasted round trip.
        if (_geminiKeyPool.HasKeys)
        {
            var satellite = await TryFetchSatelliteCropAsync(input.Latitude, input.Longitude, ct);
            if (satellite is not null)
            {
                images.Add(satellite.Value);
                usedSatellite = true;
            }
        }

        if (!string.IsNullOrWhiteSpace(input.ProposalPhotoUrl))
        {
            var photo = await TryFetchImageAsync(input.ProposalPhotoUrl, ct);
            // The seeded demo proposal photo is a 1x1 placeholder JPEG -- a vision model asked to
            // describe it would either refuse or hallucinate, neither of which is useful.
            if (photo is not null && photo.Value.Bytes.Length >= MinUsableProposalPhotoBytes)
            {
                images.Add(photo.Value);
                usedPhoto = true;
            }
        }

        if (images.Count == 0)
        {
            return AiInsightRules.FallbackProposalAssessment(input);
        }

        var prompt = BuildProposalPrompt(input, usedSatellite, usedPhoto);
        var (success, json) = await _geminiVision.CallAsync(prompt, images, ct);
        if (!success || string.IsNullOrWhiteSpace(json))
        {
            return AiInsightRules.FallbackProposalAssessment(input);
        }

        try
        {
            var doc = JsonNode.Parse(json);
            if (doc is null)
            {
                return AiInsightRules.FallbackProposalAssessment(input);
            }

            var widthRaw = doc["estimatedSidewalkWidthMeters"]?.GetValue<double>();
            var width = widthRaw.HasValue ? (decimal)widthRaw.Value : (decimal?)null;
            var obstruction = doc["obstructionLevel"]?.GetValue<string>();
            var confidence = doc["confidence"]?.GetValue<int>() ?? 0;
            var reasons = doc["reasons"]?.AsArray()
                .Select(x => x?.ToString() ?? "")
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToList() ?? new List<string>();

            return AiInsightRules.MergeProposal(input, width, obstruction, confidence, reasons, usedSatellite, usedPhoto);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse Gemini Vision response for AssessProposalSiteAsync.");
            return AiInsightRules.FallbackProposalAssessment(input);
        }
    }

    private static string BuildProposalPrompt(AiProposalSiteInput input, bool usedSatellite, bool usedPhoto)
    {
        var ruleSummary = input.RuleChecks.Count == 0
            ? "Không có cảnh báo nào từ hệ thống."
            : string.Join("; ", input.RuleChecks.Select(i => $"[{i.Severity}] {i.Message}"));

        var imageNote = (usedSatellite, usedPhoto) switch
        {
            (true, true) => "Ảnh 1 là ảnh vệ tinh (nhìn từ trên xuống, hướng Bắc ở trên, vùng chụp khoảng " +
                "80m x 80m quanh điểm đề xuất ở chính giữa ảnh). Ảnh 2 do hộ kinh doanh tự chụp tại vị trí đề xuất.",
            (true, false) => "Ảnh đính kèm là ảnh vệ tinh (nhìn từ trên xuống, hướng Bắc ở trên, vùng chụp " +
                "khoảng 80m x 80m quanh điểm đề xuất ở chính giữa ảnh).",
            _ => "Ảnh đính kèm do hộ kinh doanh tự chụp tại vị trí đề xuất.",
        };

        return $$"""
            Bạn là trợ lý khảo sát vỉa hè cho cán bộ Phường, hỗ trợ đánh giá SƠ BỘ một vị trí ô vỉa
            hè do hộ kinh doanh đề xuất, trước khi cán bộ khảo sát thực địa. Bạn KHÔNG quyết định
            duyệt hay từ chối đề xuất -- chỉ đưa ra nhận định tham khảo (BR-41).

            Căn cứ Luật Đường bộ 2024 và Nghị định 165/2024/NĐ-CP: phải chừa lối đi bộ thông thoáng
            tối thiểu 1,5 mét trên vỉa hè.

            {{imageNote}}
            Ảnh có thể không rõ nét hoặc bị cây xanh che khuất; nếu không quan sát được vỉa hè rõ
            ràng, hãy để estimatedSidewalkWidthMeters là null thay vì đoán bừa.

            Thông tin ô đề xuất: kích thước {{input.WidthMeters?.ToString() ?? "chưa rõ"}}m (rộng)
            x {{input.LengthMeters?.ToString() ?? "chưa rõ"}}m (dài), thuộc tuyến "{{input.ZoneName}}".

            Hệ thống đã tự kiểm tra các quy tắc đặt ô và cho kết quả sau (KHÔNG được mâu thuẫn với
            các cảnh báo trong nhận định của bạn): {{ruleSummary}}

            Trả về ĐÚNG định dạng JSON sau (không kèm markdown), không tự thêm trường "recommendation"
            -- hệ thống tự quyết định khuyến nghị cuối cùng từ bề rộng và các cảnh báo trên:
            {
              "estimatedSidewalkWidthMeters": số mét ước tính hoặc null nếu không quan sát được,
              "obstructionLevel": "LOW" hoặc "MEDIUM" hoặc "HIGH",
              "confidence": số từ 0 đến 100,
              "reasons": ["lý do cụ thể quan sát được trong ảnh, mỗi lý do một câu ngắn"]
            }
            """;
    }

    /// <summary>Esri World Imagery is free and keyless, the same provider already used
    /// elsewhere for satellite tiles -- no new external dependency for this crop.</summary>
    private async Task<(byte[] Bytes, string MimeType)?> TryFetchSatelliteCropAsync(double lat, double lon, CancellationToken ct)
    {
        var baseUrl = _configuration["AiCompliance:SatelliteImagery:ExportUrl"]?.Trim();
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            baseUrl = "https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/export";
        }

        var box = GeoMath.BoundingBox(lat, lon, 40); // ~80m x 80m crop centered on the proposed point
        var url = FormattableString.Invariant(
            $"{baseUrl}?bbox={box.MinLon},{box.MinLat},{box.MaxLon},{box.MaxLat}&bboxSR=4326&imageSR=4326&size=640,640&format=jpg&f=image");

        try
        {
            using var response = await _httpClient.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var mimeType = response.Content.Headers.ContentType?.MediaType;
            if (mimeType is null || !mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                // Esri returns a JSON/HTML error body, not an image, on a bad request or outage.
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            return (bytes, mimeType);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to fetch satellite crop for proposal assessment at {Lat},{Lon}", lat, lon);
            return null;
        }
    }
    #endregion

    #region Groq LLM: Geofence Drift Narrative (AIC-06)
    public async Task<IReadOnlyDictionary<long, string>?> ExplainGeofenceDriftAsync(
        IReadOnlyList<GeofenceDriftFacts> items, CancellationToken ct)
    {
        if (items.Count == 0 || !_groqKeyPool.HasKeys)
        {
            return null;
        }

        var factsJson = JsonSerializer.Serialize(items.Select(i => new
        {
            i.PermitId,
            i.SlotCode,
            i.ZoneName,
            i.ScanCount,
            i.OffSiteCount,
            i.MaxDistanceMeters,
            i.MeanOffsetMeters,
            i.MeanOffsetBearingDegrees,
            i.Pattern
        }));

        var systemPrompt = $$"""
            Bạn là trợ lý tuần tra trật tự vỉa hè. Với mỗi giấy phép dưới đây, các lượt quét QR thực
            tế đã lệch khỏi toạ độ ô được cấp phép quá mức cho phép nhiều lần. CHỈ dùng đúng các số
            liệu đã cho -- không suy đoán nguyên nhân cụ thể, không kết luận vi phạm, chỉ gợi ý cán
            bộ nên kiểm tra thực địa. Mỗi giải thích là một câu tiếng Việt ngắn gọn.
            Trả về JSON duy nhất:
            { "items": [ { "permitId": số, "explanation": "câu giải thích ngắn gọn" } ] }

            Dữ liệu các giấy phép:
            {{factsJson}}
            """;

        var (success, response) = await CallGroqChatAsync(systemPrompt, "Hãy giải thích.", ct, jsonMode: true);
        if (!success || string.IsNullOrWhiteSpace(response))
        {
            return null;
        }

        try
        {
            var array = JsonNode.Parse(response)?["items"]?.AsArray();
            if (array is null)
            {
                return null;
            }

            var result = new Dictionary<long, string>();
            foreach (var entry in array)
            {
                var permitId = entry?["permitId"]?.GetValue<long?>();
                var explanation = entry?["explanation"]?.GetValue<string>();
                if (permitId.HasValue && !string.IsNullOrWhiteSpace(explanation))
                {
                    result[permitId.Value] = explanation;
                }
            }

            return result.Count > 0 ? result : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse Groq response for ExplainGeofenceDriftAsync.");
            return null;
        }
    }
    #endregion

    #region Groq LLM: Zone Price Suggestion (AIC-07)
    public async Task<AiPriceAdvice?> AdviseZonePriceAsync(ZonePriceFacts facts, CancellationToken ct)
    {
        if (!_groqKeyPool.HasKeys)
        {
            return null;
        }

        var factsJson = JsonSerializer.Serialize(new
        {
            facts.ZoneName,
            facts.CurrentPricePerDay,
            facts.WindowDays,
            facts.SlotCount,
            facts.OccupiedSlotDays,
            facts.AvailableSlotDays,
            facts.OccupancyPercent,
            facts.ApplicationsInWindow,
            facts.RejectedApplications,
            facts.PendingApplications,
            facts.ActiveHolds,
            facts.Direction,
            facts.BaselinePricePerDay,
            facts.MinAllowedPricePerDay,
            facts.MaxAllowedPricePerDay,
            AvailableFrom = facts.AvailableFrom?.ToString("HH:mm"),
            AvailableTo = facts.AvailableTo?.ToString("HH:mm"),
        });

        var systemPrompt = $$"""
            Bạn là trợ lý tư vấn giá thuê vỉa hè cho cán bộ Phường. Hệ thống đã tự tính tỉ lệ lấp
            đầy và một mức giá cơ sở theo quy tắc cố định. Nhiệm vụ của bạn: đề xuất MỘT mức giá
            mỗi ngày nằm TRONG khoảng [minAllowedPricePerDay, maxAllowedPricePerDay] cho sẵn (tuyệt
            đối không được ra ngoài khoảng này), và viết một đoạn giải thích ngắn gọn cho cán bộ.
            Hợp đồng thuê tính theo NGÀY -- tuyệt đối không bịa số liệu lấp đầy theo giờ. Đây chỉ là
            gợi ý tham khảo, quyết định cuối cùng thuộc cán bộ Phường (BR-41).
            Trả về JSON duy nhất:
            { "proposedPricePerDay": số tiền VND, "explanation": "đoạn giải thích ngắn gọn" }

            Dữ liệu tuyến:
            {{factsJson}}
            """;

        var (success, response) = await CallGroqChatAsync(systemPrompt, "Hãy đề xuất giá.", ct, jsonMode: true);
        if (!success || string.IsNullOrWhiteSpace(response))
        {
            return null;
        }

        try
        {
            var doc = JsonNode.Parse(response);
            var price = doc?["proposedPricePerDay"]?.GetValue<decimal>();
            var explanation = doc?["explanation"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(explanation))
            {
                return null;
            }

            return new AiPriceAdvice(price, explanation);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse Groq response for AdviseZonePriceAsync.");
            return null;
        }
    }
    #endregion

    #region Groq LLM: Legal Classification & Sanction Drafting (Mau MBB01 -- ND 118/2021/NĐ-CP)
    public async Task<AiLegalSuggestion> ClassifyAndDraftAsync(
        string? description,
        IReadOnlyList<PenaltyScheduleItemDto> availableSchedules,
        CancellationToken ct)
    {
        if (availableSchedules.Count == 0)
        {
            return new AiLegalSuggestion(
                "UNKNOWN", null, null, null,
                HanhViViPham: "Chưa xác định — Phường chưa cấu hình khung xử phạt (WARD-03).",
                BienPhapKhacPhuc: "",
                IsAiGenerated: false);
        }

        var text = (description ?? "").Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            var def = availableSchedules[0];
            return DraftFromSchedule(def, hanhVi: $"Hành vi: {def.ViolationTypeName}.", isAiGenerated: false);
        }

        // Try Groq LLM for intelligent classification (which schedule fits the description),
        // never for the legal citation or amount -- those are always copied verbatim from the
        // matched PenaltyFeeSchedules row below, regardless of what the model returns.
        if (_groqKeyPool.HasKeys)
        {
            var schedulesJson = JsonSerializer.Serialize(availableSchedules.Select(s => new
            {
                s.ScheduleId,
                s.ViolationType,
                s.ViolationTypeName
            }));

            var systemPrompt = $$"""
                Bạn là trợ lý phân loại vi phạm trật tự vỉa hè tại Việt Nam.
                Nhiệm vụ DUY NHẤT: đọc mô tả hiện trường của cán bộ và chọn ĐÚNG MỘT 'scheduleId' phù hợp nhất
                từ danh sách khung xử phạt Phường đã cấu hình dưới đây, rồi tóm tắt lại hành vi bằng văn phong
                hành chính (không kèm căn cứ pháp lý, không kèm số tiền — hai mục đó hệ thống tự điền từ khung đã chọn).
                Trả về JSON duy nhất:
                {
                  "scheduleId": số ID khung phạt (bắt buộc phải có trong danh sách),
                  "hanhViViPham": "Mô tả hành vi vi phạm bằng văn phong biên bản hành chính, dựa trên mô tả hiện trường",
                  "bienPhapKhacPhuc": "Biện pháp khắc phục hậu quả đề xuất (VD: buộc thu dọn vật dụng lấn chiếm trong 2 giờ)"
                }

                Danh sách khung xử phạt của Phường (chỉ được chọn 1 trong các scheduleId sau, KHÔNG được tự tạo mã mới):
                {{schedulesJson}}
                """;

            var userPrompt = $"Mô tả vi phạm hiện trường: \"{text}\"";

            var (groqSuccess, groqResponse) = await CallGroqChatAsync(systemPrompt, userPrompt, ct, jsonMode: true);
            if (groqSuccess && !string.IsNullOrWhiteSpace(groqResponse))
            {
                try
                {
                    var doc = JsonNode.Parse(groqResponse);
                    var schedId = doc?["scheduleId"]?.GetValue<int?>();
                    var matched = availableSchedules.FirstOrDefault(s => s.ScheduleId == schedId);

                    if (matched != null)
                    {
                        var hanhVi = doc?["hanhViViPham"]?.GetValue<string?>();
                        var bienPhap = doc?["bienPhapKhacPhuc"]?.GetValue<string?>();
                        return DraftFromSchedule(
                            matched,
                            hanhVi: string.IsNullOrWhiteSpace(hanhVi) ? $"Hành vi: {matched.ViolationTypeName}." : hanhVi!,
                            bienPhap: bienPhap,
                            isAiGenerated: true);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to parse Groq response for ClassifyAndDraftAsync.");
                }
            }
        }

        // Deterministic keyword fallback (no LLM call succeeded or configured).
        var picked = PickSchedule(text.ToUpperInvariant(), availableSchedules);
        return DraftFromSchedule(picked, hanhVi: $"Hành vi: {picked.ViolationTypeName}.", isAiGenerated: false);
    }

    /// <summary>
    /// The only place AiLegalSuggestion is constructed with a real schedule -- LegalBasis and
    /// SuggestedPenaltyAmount always come from <paramref name="schedule"/> (the DB row), never
    /// from model output, no matter what the LLM path above parsed.
    /// </summary>
    private static AiLegalSuggestion DraftFromSchedule(
        PenaltyScheduleItemDto schedule, string hanhVi, bool isAiGenerated, string? bienPhap = null) =>
        new(
            schedule.ViolationType,
            schedule.ScheduleId,
            schedule.LegalBasis,
            schedule.PenaltyAmount,
            HanhViViPham: hanhVi,
            BienPhapKhacPhuc: string.IsNullOrWhiteSpace(bienPhap)
                ? "Buộc khôi phục lại tình trạng ban đầu, thu dọn vật dụng lấn chiếm trong thời hạn cán bộ ấn định."
                : bienPhap,
            IsAiGenerated: isAiGenerated);
    #endregion

    #region Groq LLM: Vendor Assistant Chatbot
    public async Task<string> AnswerVendorAssistantAsync(string question, string? context, CancellationToken ct)
    {
        if (!_groqKeyPool.HasKeys)
        {
            return "Trợ lý StreetBiz: Hệ thống đang vận hành ở chế độ cơ bản. Bạn có thể vào mục 'Ô thuê' để xem sơ đồ điểm bán, 'Đăng ký kinh doanh' để nộp hồ sơ, hoặc 'Tài chính' để tra cứu lệ phí tạm thời sử dụng hè phố.";
        }

        const string systemPrompt = """
            Bạn là Trợ lý StreetBiz - Cố vấn pháp lý và quy chuẩn vỉa hè cho Hộ kinh doanh tại Việt Nam (thí điểm Đà Nẵng).
            Căn cứ pháp lý áp dụng:
            - Luật Đường bộ 2024 (Điều 77: Sử dụng tạm thời một phần lòng đường, vỉa hè vào mục đích khác phải được cơ quan có thẩm quyền cấp phép).
            - Nghị định 165/2024/NĐ-CP (Điều 21: Thủ tục, điều kiện cấp phép sử dụng tạm thời lòng đường, hè phố).
            - Quy chuẩn hè phố: Phải chừa lại tối thiểu 1.5 mét cho người đi bộ, kinh doanh đúng vị trí ô được cấp phép và trong khung giờ quy định.
            - Nghị định 168/2024/NĐ-CP: Xử phạt vi phạm hành chính trong lĩnh vực giao thông đường bộ và trật tự đô thị.
            - Luật Phí và Lệ phí 2015: Thu phí sử dụng tạm thời vỉa hè theo ngày/tháng.

            Quy tắc ứng xử:
            1. Trả lời bằng tiếng Việt lịch sự, rõ ràng, dễ hiểu cho người bán hàng rong và hộ kinh doanh nhỏ.
            2. Trích dẫn đúng tên luật và nghị định khi liên quan đến quyền lợi hoặc xử phạt.
            3. Luôn lưu ý rằng các ý kiến tư vấn mang tính chất hướng dẫn, quyết định cấp phép và xử phạt thuộc thẩm quyền của UBND Phường.
            4. Chỉ trả lời nội dung liên quan đến StreetBiz và việc kinh doanh trên vỉa hè. Chủ đề khác thì từ chối lịch sự và nói rõ chỉ hỗ trợ StreetBiz.
            """;

        var userPrompt = string.IsNullOrWhiteSpace(context)
            ? question
            : $"Ngữ cảnh người dùng: {context}\n\nCâu hỏi: {question}";

        var (success, response) = await CallGroqChatAsync(systemPrompt, userPrompt, ct, jsonMode: false);
        if (success && !string.IsNullOrWhiteSpace(response))
        {
            return response;
        }

        return "Xin lỗi, hiện tại tôi chưa thể xử lý câu hỏi của bạn. Vui lòng liên hệ trực tiếp Bộ phận Tiếp nhận và Trả kết quả của UBND Phường để được hướng dẫn chi tiết.";
    }
    #endregion

    #region Helper Methods
    private static PenaltyScheduleItemDto PickSchedule(string descriptionUpper, IReadOnlyList<PenaltyScheduleItemDto> schedules)
    {
        (string Type, string[] Keywords)[] rules =
        [
            // Price complaints first (BUY-07): their wording ("bán", "kinh doanh") would otherwise
            // fall through to the encroachment rule below.
            ("PRICE_ABOVE_POSTED", ["CAO HƠN GIÁ NIÊM YẾT", "BỊ TÍNH CAO", "BÁN CAO", "OVERCHARGE"]),
            ("PRICE_NOT_POSTED", ["KHÔNG NIÊM YẾT", "KHÔNG TREO BẢNG GIÁ", "PRICE NOT POSTED"]),
            ("EXPIRED_OR_INVALID_PERMIT",["HẾT HẠN", "KHÔNG PHÉP", "SAI NỘI DUNG", "EXPIRED", "INVALID"]),
            ("HYGIENE_LITTERING", ["RÁC", "VỆ SINH", "TRASH", "LITTER"]),
            ("OBSTRUCT_PUBLIC_ORDER", ["CẢN TRỞ", "AN NINH", "OBSTRUCT"]),
            ("STREET_VENDING_RESTRICTED", ["HÀNG RONG", "TUYẾN CẤM", "VENDING"]),
            ("UNAUTHORIZED_BUSINESS_USE", ["LẤN CHIẾM", "BÀY BÁN", "KINH DOANH", "ENCROACH"]),
        ];

        foreach (var (type, keywords) in rules)
        {
            if (keywords.Any(descriptionUpper.Contains) &&
                schedules.FirstOrDefault(s => s.ViolationType == type) is { } match)
            {
                return match;
            }
        }

        return schedules[0];
    }

    private static AiEncroachmentResult FallbackEncroachment() => new(
        DetectedEncroachment: false,
        EncroachmentDistanceCm: 0,
        Analysis: "[Hệ thống — chưa xác minh bằng AI] Không thể tải hoặc phân tích ảnh hiện trường. Cán bộ cần kiểm tra trực tiếp.",
        VisualCues: Array.Empty<string>(),
        IsAiGenerated: false);

    private static string NormalizeForCompare(string s) =>
        s.Trim().ToUpperInvariant();

    private async Task<(byte[] Bytes, string MimeType)?> TryFetchImageAsync(string url, CancellationToken ct)
    {
        // 1. If stored locally in EvidenceFiles storage, read directly from disk
        if (_fileStorage != null && EvidenceFiles.TryParseUrl(url, out var ownerUserId, out var fileName))
        {
            try
            {
                var storagePath = EvidenceFiles.StoragePath(ownerUserId, fileName);
                using var stream = await _fileStorage.OpenReadAsync(storagePath, ct);
                if (stream != null)
                {
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms, ct);
                    var bytes = ms.ToArray();
                    var ext = Path.GetExtension(fileName);
                    var mime = EvidenceFiles.ContentTypes.TryGetValue(ext, out var ctType) ? ctType : "image/jpeg";
                    return (bytes, mime);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read evidence file from local storage: {Url}", url);
            }
        }

        // 2. Data URI (Base64)
        if (url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var commaIndex = url.IndexOf(',');
                if (commaIndex > 0)
                {
                    var header = url[..commaIndex];
                    var base64 = url[(commaIndex + 1)..];
                    var mime = header.Split(';')[0].Replace("data:", "");
                    var bytes = Convert.FromBase64String(base64);
                    return (bytes, mime);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to parse data URI image");
            }
        }

        // 3. HTTP URL
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var response = await _httpClient.GetAsync(url, ct);
                if (response.IsSuccessStatusCode)
                {
                    var bytes = await response.Content.ReadAsByteArrayAsync(ct);
                    var mimeType = response.Content.Headers.ContentType?.MediaType ?? GuessMimeType(url);
                    return (bytes, mimeType);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to fetch image bytes via HTTP from {Url}", url);
            }
        }

        return null;
    }

    private static string GuessMimeType(string url) => url.ToLowerInvariant() switch
    {
        var u when u.EndsWith(".png") => "image/png",
        var u when u.EndsWith(".webp") => "image/webp",
        _ => "image/jpeg"
    };

    /// <summary>Thin wrapper kept so every existing call site below reads unchanged; the actual
    /// key-pool rotation / retry logic now lives in GeminiVisionClient, shared with
    /// FptAiKycService's own Gemini fallback.</summary>
    private Task<(bool Success, string? Content)> CallGeminiVisionAsync(
        string prompt, byte[] imageBytes, string mimeType, CancellationToken ct) =>
        _geminiVision.CallAsync(prompt, [(imageBytes, mimeType)], ct);

    private async Task<(bool Success, string? Content)> CallGroqChatAsync(
        string systemPrompt, string userPrompt, CancellationToken ct, bool jsonMode = true)
    {
        if (!_groqKeyPool.HasKeys)
        {
            _logger.LogWarning("No Groq API keys configured in AiCompliance:Groq:ApiKeys or ApiKey.");
            return (false, null);
        }

        var model = _configuration["AiCompliance:Groq:Model"]?.Trim();
        if (string.IsNullOrWhiteSpace(model)) model = "llama-3.3-70b-versatile";

        var maxTokensStr = _configuration["AiCompliance:Groq:MaxTokens"]?.Trim();
        var maxTokens = int.TryParse(maxTokensStr, out var m) && m > 0 ? m : 4096;

        const string url = "https://api.groq.com/openai/v1/chat/completions";

        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = systemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = userPrompt }
            },
            ["temperature"] = 0.2,
            ["max_tokens"] = maxTokens
        };

        if (jsonMode)
        {
            payload["response_format"] = new JsonObject { ["type"] = "json_object" };
        }

        var payloadJson = payload.ToJsonString();
        var keysToTry = _groqKeyPool.GetAllKeysInOrder();

        for (int attempt = 0; attempt < keysToTry.Length; attempt++)
        {
            var apiKey = keysToTry[attempt];
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                request.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");

                var response = await _httpClient.SendAsync(request, ct);
                if (response.IsSuccessStatusCode)
                {
                    var responseBody = await response.Content.ReadAsStringAsync(ct);
                    var doc = JsonNode.Parse(responseBody);
                    var text = doc?["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
                    return (!string.IsNullOrWhiteSpace(text), text);
                }

                var error = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning(
                    "Groq API call with key [..{KeySuffix}] failed with code {StatusCode}: {Error}",
                    apiKey.Length > 8 ? apiKey[^8..] : apiKey,
                    response.StatusCode,
                    error);

                // If 429 (Too Many Requests), 403 (Quota Limit), or 503 (Overloaded), try next key in pool
                if ((int)response.StatusCode == 429 || (int)response.StatusCode == 403 || (int)response.StatusCode == 503)
                {
                    if (attempt < keysToTry.Length - 1)
                    {
                        _logger.LogInformation("Failing over to next Groq API key in pool (attempt {Attempt}/{Total})...", attempt + 2, keysToTry.Length);
                        continue;
                    }
                }

                return (false, null);
            }
            catch (Exception ex) when (attempt < keysToTry.Length - 1)
            {
                _logger.LogWarning(ex, "Exception calling Groq API with key [..{KeySuffix}], failing over to next key...", apiKey.Length > 8 ? apiKey[^8..] : apiKey);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Exception calling Groq API after trying {Total} keys.", keysToTry.Length);
                return (false, null);
            }
        }

        return (false, null);
    }
    #endregion

}

/// <summary>
/// Round-robin rotation state for one provider's key pool, thread-safe via
/// Interlocked.Increment. Deliberately NOT a nested/inline field of
/// AiComplianceService: that class is registered via AddHttpClient, whose typed
/// client has Transient lifetime by default -- a fresh instance (and a reset
/// counter) per DI resolution, which is effectively once per request. An
/// ApiKeyPool built inline in AiComplianceService's constructor would always
/// restart at key[0] on almost every call, silently defeating true rotation
/// across requests (it would only ever fail over within a single request that
/// itself makes 2+ AI calls). Registering the pools as their own Singleton and
/// injecting them keeps the counter alive for the process lifetime instead.
/// </summary>
public sealed class ApiKeyPool
{
    private readonly string[] _keys;
    private int _currentIndex = -1;

    public ApiKeyPool(IConfiguration config, string sectionPath, string singleKeyPath)
    {
        var keys = config.GetSection(sectionPath).Get<string[]>()?
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .Distinct()
            .ToArray();

        if (keys == null || keys.Length == 0)
        {
            var singleKey = config[singleKeyPath]?.Trim();
            if (!string.IsNullOrWhiteSpace(singleKey))
            {
                keys = [singleKey];
            }
        }

        _keys = keys ?? Array.Empty<string>();
    }

    public bool HasKeys => _keys.Length > 0;
    public int Count => _keys.Length;

    public string[] GetAllKeysInOrder()
    {
        if (_keys.Length == 0) return Array.Empty<string>();
        if (_keys.Length == 1) return _keys;

        var start = (int)((uint)Interlocked.Increment(ref _currentIndex) % (uint)_keys.Length);
        var result = new string[_keys.Length];
        for (int i = 0; i < _keys.Length; i++)
        {
            result[i] = _keys[(start + i) % _keys.Length];
        }
        return result;
    }
}

/// <summary>Singleton home for every provider's key pool -- see ApiKeyPool's remarks.</summary>
public sealed class AiKeyPools
{
    public ApiKeyPool Gemini { get; }
    public ApiKeyPool Groq { get; }

    /// <summary>FPT.AI ID Recognition (CCCD OCR): AiCompliance:FptAi:ApiKeys, or the single ApiKey.</summary>
    public ApiKeyPool FptIdRecognition { get; }

    /// <summary>FPT.AI Facematch is a separate product with its own keys: AiCompliance:FptAi:FaceMatchApiKeys,
    /// or the single FaceMatchApiKey.</summary>
    public ApiKeyPool FptFaceMatch { get; }

    /// <summary>Gemini model -> until when it is skipped after it was overloaded or timed out
    /// (GeminiVisionClient). Lives here because this class is the singleton every caller shares.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> GeminiModelCooldowns { get; } = new();

    public AiKeyPools(IConfiguration configuration)
    {
        Gemini = new ApiKeyPool(configuration, "AiCompliance:Gemini:ApiKeys", "AiCompliance:Gemini:ApiKey");
        Groq = new ApiKeyPool(configuration, "AiCompliance:Groq:ApiKeys", "AiCompliance:Groq:ApiKey");
        FptIdRecognition = new ApiKeyPool(configuration, "AiCompliance:FptAi:ApiKeys", "AiCompliance:FptAi:ApiKey");
        FptFaceMatch = new ApiKeyPool(configuration, "AiCompliance:FptAi:FaceMatchApiKeys", "AiCompliance:FptAi:FaceMatchApiKey");
    }
}
