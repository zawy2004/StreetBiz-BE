using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.VendorKyc;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// REG-02 eKYC on VNPT eKYC (see VnptEkycClient for authentication):
///   - CCCD OCR: both sides in one call (POST /ai/v1/ocr/id), or the front alone
///     (/ai/v1/ocr/id/front) when there is no back photo or VNPT refused the pair. Gemini Vision
///     reads the card when VNPT gives no answer at all (not configured, token expired, quota,
///     down) or refuses the front photo.
///   - Liveness of the portrait (POST /ai/v1/face/liveness): VNPT only. A language model cannot
///     tell a live face from a photo of one reliably, so when VNPT gives no answer the result says
///     "not checked" and the officer checks in person.
///
/// Both sides of the card are read because the fields live on different faces: the front
/// carries id/name/dob/sex/nationality/address, while ngày cấp and nơi cấp (and dân tộc on the
/// older cards) exist only on the back.
///
/// Everything returned is decision support (BR-41/42): the applicant may correct any value,
/// and a Ward Authority officer still confirms identity by hand, comparing the portrait with the
/// card photo, before an enrollment can be approved. Liveness says the portrait is a live person;
/// it does not say that person owns the card.
/// </summary>
public sealed class VnptEkycService(
    VnptEkycClient vnpt,
    ILogger<VnptEkycService> logger,
    IFileStorage fileStorage,
    GeminiVisionClient geminiVision) : IKycVerificationService
{
    private const int LowConfidenceThreshold = 85;
    private const string BackMissing = "Chưa có ảnh mặt sau CCCD — dân tộc, ngày cấp và nơi cấp cần nhập thủ công.";
    private const string BackUnreadable = "Không đọc được ảnh mặt sau CCCD — dân tộc, ngày cấp và nơi cấp cần nhập thủ công.";

    /// <summary>Longest a vendor waits for one eKYC request (VNPT, then Gemini), under the web
    /// client's 60 s timeout for these two endpoints. Past it the answer is "enter it by hand".</summary>
    private static readonly TimeSpan RequestBudget = TimeSpan.FromSeconds(45);

    public async Task<KycIdCardExtraction> ExtractIdCardAsync(
        string frontFileUrl, string? backFileUrl, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(RequestBudget);
        try
        {
            return await ExtractIdCardWithinBudgetAsync(frontFileUrl, backFileUrl, budget.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("CCCD OCR ran past its {Seconds} s budget.", RequestBudget.TotalSeconds);
            return FailedExtraction(KycMessages.TookTooLong);
        }
    }

    public async Task<KycLivenessResult> CheckLivenessAsync(string selfieFileUrl, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(RequestBudget);
        try
        {
            return await CheckLivenessWithinBudgetAsync(selfieFileUrl, budget.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Liveness check ran past its {Seconds} s budget.", RequestBudget.TotalSeconds);
            return FailedLiveness(KycMessages.TookTooLong);
        }
    }

    private async Task<KycIdCardExtraction> ExtractIdCardWithinBudgetAsync(
        string frontFileUrl, string? backFileUrl, CancellationToken ct)
    {
        var front = await TryReadFileAsync(frontFileUrl, ct);
        if (front is null)
        {
            return FailedExtraction(KycMessages.ProviderUnavailable);
        }

        var hasBackPhoto = !string.IsNullOrWhiteSpace(backFileUrl);
        var back = hasBackPhoto ? await TryReadFileAsync(backFileUrl!, ct) : null;

        return await ExtractViaVnptAsync(front.Value, back, hasBackPhoto, ct)
            ?? await ExtractViaGeminiAsync(front.Value, back, hasBackPhoto, ct)
            ?? FailedExtraction(KycMessages.ProviderUnavailable);
    }

    private async Task<KycLivenessResult> CheckLivenessWithinBudgetAsync(string selfieFileUrl, CancellationToken ct)
    {
        var selfie = await TryReadFileAsync(selfieFileUrl, ct);
        if (selfie is null)
        {
            return FailedLiveness(KycMessages.LivenessUnavailable);
        }

        var upload = await vnpt.UploadAsync(selfie.Value, "chan-dung", ct);
        if (upload.Outcome != VnptEkycClient.Outcome.Answered)
        {
            return FailedLiveness(KycMessages.LivenessUnavailable);
        }

        var answer = await vnpt.PostAsync("/ai/v1/face/liveness", new JsonObject { ["img"] = Hash(upload) }, ct);
        return answer.Outcome switch
        {
            VnptEkycClient.Outcome.Answered => LivenessFrom(answer.Data!),
            VnptEkycClient.Outcome.Rejected => FailedLiveness(KycMessages.LivenessPhotoRejected),
            _ => FailedLiveness(KycMessages.LivenessUnavailable),
        };
    }

    #region Primary: VNPT eKYC
    /// <summary>Null means "VNPT gave no usable reading" (no answer, or the front was refused) --
    /// the caller tries Gemini. A refused back with a readable front is still VNPT's reading,
    /// returned with a warning, exactly as before the switch.</summary>
    private async Task<KycIdCardExtraction?> ExtractViaVnptAsync(
        (byte[] Bytes, string MimeType) front, (byte[] Bytes, string MimeType)? back, bool hasBackPhoto, CancellationToken ct)
    {
        if (!vnpt.IsConfigured)
        {
            logger.LogInformation("VNPT eKYC is not configured -- trying Gemini for CCCD OCR.");
            return null;
        }

        var frontHash = await vnpt.UploadAsync(front, "cccd-mat-truoc", ct);
        if (frontHash.Outcome != VnptEkycClient.Outcome.Answered)
        {
            return null;
        }

        var warnings = new List<string>();
        var readBack = false;
        JsonNode? data = null;

        if (back is not null)
        {
            var backHash = await vnpt.UploadAsync(back.Value, "cccd-mat-sau", ct);
            if (backHash.Outcome == VnptEkycClient.Outcome.Unavailable)
            {
                return null;
            }

            if (backHash.Outcome == VnptEkycClient.Outcome.Answered)
            {
                var both = await vnpt.PostAsync("/ai/v1/ocr/id", new JsonObject
                {
                    ["img_front"] = Hash(frontHash),
                    ["img_back"] = Hash(backHash),
                    ["type"] = -1,
                    ["validate_postcode"] = true,
                    ["crop_param"] = "0,0",
                }, ct);
                if (both.Outcome == VnptEkycClient.Outcome.Unavailable)
                {
                    return null;
                }

                if (both.Outcome == VnptEkycClient.Outcome.Answered)
                {
                    data = both.Data;
                    readBack = true;
                }
            }
        }

        if (data is null)
        {
            var frontOnly = await vnpt.PostAsync("/ai/v1/ocr/id/front", new JsonObject
            {
                ["img_front"] = Hash(frontHash),
                ["type"] = -1,
                ["validate_postcode"] = true,
                ["crop_param"] = "0,0",
            }, ct);
            if (frontOnly.Outcome != VnptEkycClient.Outcome.Answered)
            {
                return null;
            }

            data = frontOnly.Data!;
            if (hasBackPhoto)
            {
                warnings.Add(BackUnreadable);
            }
        }

        if (!hasBackPhoto)
        {
            warnings.Add(BackMissing);
        }

        return ExtractionFrom(data, readBack, warnings);
    }

    private static KycIdCardExtraction ExtractionFrom(JsonNode data, bool readBack, List<string> warnings)
    {
        var idNumber = VnptIdCard.Text(data, "id");

        // A card photographed the wrong way round is a common upload mistake: the reading then
        // has no number but back-side fields. Say so rather than silently pre-filling the form
        // with nothing.
        if (idNumber is null && VnptIdCard.Text(data, "issue_date") is not null)
        {
            warnings.Add("Ảnh tải lên ở ô \"mặt trước\" có vẻ là mặt sau CCCD. Vui lòng kiểm tra lại.");
        }

        if (idNumber is not null && !(idNumber.Length == 12 && idNumber.All(char.IsDigit)))
        {
            warnings.Add($"Số CCCD đọc được (\"{idNumber}\") không đúng định dạng 12 chữ số — cán bộ cần đối chiếu bản gốc.");
        }

        warnings.AddRange(VnptIdCard.Warnings(data));

        var fullName = VnptIdCard.Text(data, "name");
        var dob = VnptIdCard.Text(data, "birth_day");
        var address = VnptIdCard.Address(data);
        var issueDate = readBack ? VnptIdCard.Text(data, "issue_date") : null;
        var issuePlace = readBack ? VnptIdCard.IssuePlace(data) : null;

        var confidence = VnptIdCard.ConfidencePercent(
            data,
            ("id", idNumber), ("name", fullName), ("birth_day", dob), ("recent_location", address),
            ("issue_date", issueDate), ("issue_place", issuePlace));

        var distinctWarnings = warnings.Distinct().ToList();
        return new KycIdCardExtraction(
            IdNumber: idNumber,
            FullName: fullName,
            DateOfBirth: ParseDate(dob),
            Gender: MapGender(VnptIdCard.Text(data, "gender")),
            Nationality: VnptIdCard.Text(data, "nationality"),
            // The chip CCCD does not print dân tộc; older cards do, on the back.
            Ethnicity: readBack ? VnptIdCard.Text(data, "nation") ?? VnptIdCard.Text(data, "ethnicity") : null,
            PermanentAddress: address,
            IdIssuedDate: ParseDate(issueDate),
            IdIssuedPlace: issuePlace,
            ConfidencePercent: confidence,
            NeedsManualVerification: confidence < LowConfidenceThreshold || distinctWarnings.Count > 0,
            Warnings: distinctWarnings,
            IsAiGenerated: true,
            Summary: $"[AI - {VnptEkycClient.ProviderName}] Đã đọc {(readBack ? "hai mặt" : "mặt trước")} CCCD, độ tin cậy {confidence}%. "
                   + "Vui lòng kiểm tra và sửa lại các trường chưa đúng trước khi nộp hồ sơ.",
            Provider: VnptEkycClient.ProviderName);
    }

    private static KycLivenessResult LivenessFrom(JsonNode data)
    {
        var isLive = VnptIdCard.Text(data, "liveness") == "success";
        var message = VnptIdCard.Text(data, "liveness_msg");
        var probability = VnptIdCard.Number(data["liveness_prob"]);
        double? score = probability is null ? null : Math.Round(Math.Clamp(probability.Value, 0, 1) * 100, 2);

        var warnings = new List<string>();
        if (!isLive)
        {
            warnings.Add(message ?? "VNPT eKYC chưa xác nhận ảnh được chụp từ người thật.");
        }
        if (VnptIdCard.Text(data, "blur_face") == "yes")
        {
            warnings.Add("Ảnh khuôn mặt bị mờ — chụp lại nơi đủ sáng, giữ máy chắc tay.");
        }
        if (VnptIdCard.Text(data, "is_eye_open") == "no")
        {
            warnings.Add("Mắt đang nhắm — mở mắt nhìn thẳng vào camera.");
        }
        if (data["multiple_faces_details"] is JsonObject faces && faces.Any(pair => VnptIdCard.IsTrue(pair.Value)))
        {
            warnings.Add("Có nhiều khuôn mặt trong ảnh — chỉ một người trong khung hình.");
        }
        if (VnptIdCard.Text(data, "background_warning") == "yes")
        {
            warnings.Add("Phông nền có dấu hiệu bất thường (có thể là ảnh chụp lại).");
        }

        var scoreText = score is null ? "" : $" (điểm của VNPT {score.Value.ToString("0.##", CultureInfo.InvariantCulture)}%)";
        return new KycLivenessResult(
            IsLive: isLive,
            ScorePercent: score,
            NeedsManualVerification: !isLive,
            Warnings: warnings.Distinct().ToList(),
            IsAiGenerated: true,
            Summary: isLive
                ? $"[AI - {VnptEkycClient.ProviderName}] Ảnh chân dung được chụp từ người thật{scoreText}. Kết quả này không so với ảnh trên CCCD."
                : $"[AI - {VnptEkycClient.ProviderName}] Chưa xác nhận người thật{scoreText}: {message ?? "ảnh không đạt"}. Chụp lại thẳng mặt, đủ sáng.",
            Provider: VnptEkycClient.ProviderName);
    }

    private static string Hash(VnptEkycClient.Answer upload) => upload.Data!.GetValue<string>();
    #endregion

    #region Fallback: Gemini Vision
    /// <summary>
    /// Reads the same fields VNPT would, from one Gemini call with both card photos attached
    /// (Gemini takes multiple images per request, so front+back go in together rather than as
    /// two round trips). Unlike VNPT's per-field confidence scores, this is a single holistic
    /// confidence from the model, labelled distinctly ("Gemini Vision") so the reviewing officer
    /// never confuses it with VNPT's calibrated per-field output.
    /// </summary>
    private async Task<KycIdCardExtraction?> ExtractViaGeminiAsync(
        (byte[] Bytes, string MimeType) front, (byte[] Bytes, string MimeType)? back, bool hasBackPhoto, CancellationToken ct)
    {
        const string prompt = """
            Bạn đọc Căn cước công dân (CCCD) / Thẻ căn cước Việt Nam để điền trước biểu mẫu đăng ký hộ
            kinh doanh. Ảnh thứ nhất là MẶT TRƯỚC. Nếu có ảnh thứ hai, đó là MẶT SAU. Nếu hai ảnh bị
            đảo (ảnh thứ nhất có mã MRZ/vân tay), vẫn đọc đúng từng mặt và ghi vào "warning".

            Nguyên tắc: chỉ chép đúng chữ in trên thẻ, giữ nguyên dấu tiếng Việt; trường không có
            hoặc không đọc rõ thì để null; tuyệt đối không suy đoán, không điền giá trị phổ biến.

            Có ba mẫu thẻ:
            - CCCD mã vạch (2016) và CCCD gắn chip (2021): mặt trước có Số, Họ và tên, Ngày sinh, Giới
              tính, Quốc tịch, Quê quán, Nơi thường trú. Mặt sau có ngày cấp ("Ngày, tháng, năm") và
              chức danh "Cục trưởng Cục Cảnh sát quản lý hành chính về trật tự xã hội".
            - Thẻ căn cước (2024): mặt trước có Số định danh cá nhân, Họ, chữ đệm và tên khai sinh,
              Ngày sinh, Giới tính, Quốc tịch. Mặt sau có Nơi cư trú, Nơi đăng ký khai sinh, Ngày cấp,
              cơ quan cấp là Bộ Công an.

            Các trường:
            - idNumber: đúng 12 chữ số của Số / Số định danh cá nhân; null nếu không đọc đủ 12 số.
            - fullName: họ tên viết HOA, đủ dấu, đúng như in.
            - dob: ngày sinh DD/MM/YYYY.
            - gender: "Nam" hoặc "Nữ".
            - nationality: quốc tịch như in (thường "Việt Nam").
            - permanentAddress: "Nơi thường trú" (mẫu 2016/2021) hoặc "Nơi cư trú" (mẫu 2024), nối các
              dòng bằng dấu phẩy. KHÔNG lấy "Quê quán" hay "Nơi đăng ký khai sinh".
            - ethnicity: dân tộc CHỈ khi thẻ có in mục "Dân tộc"; CCCD gắn chip và thẻ căn cước 2024
              không in mục này nên trả null, không được đoán.
            - idIssuedDate: ngày cấp DD/MM/YYYY ở mặt sau.
            - idIssuedPlace: nơi cấp ở mặt sau. Mẫu 2016/2021: "Cục Cảnh sát QLHC về TTXH" (viết gọn
              chức danh in trên thẻ). Mẫu 2024: "Bộ Công an".

            Đối chiếu bằng mã MRZ ở mặt sau (ba dòng bắt đầu bằng "IDVNM"): dòng 1 có 12 số CCCD sau
            9 số đầu; dòng 2 bắt đầu bằng ngày sinh YYMMDD, tiếp theo là chữ số kiểm tra và giới tính
            (M = Nam, F = Nữ). Nếu MRZ khác số CCCD, ngày sinh hoặc giới tính đọc ở mặt trước, giữ giá
            trị in ở mặt trước và ghi rõ chỗ lệch vào "warning".

            confidencePercent (0-100): 100 nếu ảnh rõ và mọi trường đọc chắc chắn, MRZ khớp; trừ điểm
            nếu mờ, nghiêng, lóa, che khuất, MRZ lệch; dưới 50 nếu có dấu hiệu chụp lại màn hình,
            photocopy hoặc chỉnh sửa.
            warning: mô tả ngắn các vấn đề trên bằng tiếng Việt, null nếu không có.

            CHỈ trả về DUY NHẤT một JSON hợp lệ, không markdown, không giải thích:
            {
              "idNumber": "chuỗi 12 chữ số hoặc null",
              "fullName": "hoặc null",
              "dob": "DD/MM/YYYY hoặc null",
              "gender": "Nam/Nữ hoặc null",
              "nationality": "hoặc null",
              "permanentAddress": "hoặc null",
              "ethnicity": "hoặc null",
              "idIssuedDate": "DD/MM/YYYY hoặc null",
              "idIssuedPlace": "hoặc null",
              "confidencePercent": 0-100,
              "warning": "mô tả ngắn hoặc null"
            }
            """;

        var images = hasBackPhoto && back is not null
            ? new[] { front, back.Value }
            : [front];

        var (success, json) = await geminiVision.CallAsync(prompt, images, ct);
        if (!success || string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var doc = JsonNode.Parse(json);
            if (doc is null)
            {
                return null;
            }

            var warnings = new List<string>();
            var warning = doc["warning"]?.GetValue<string?>();
            if (!string.IsNullOrWhiteSpace(warning))
            {
                warnings.Add(warning);
            }
            if (!hasBackPhoto)
            {
                warnings.Add(BackMissing);
            }

            var confidence = Math.Clamp(doc["confidencePercent"]?.GetValue<int?>() ?? 0, 0, 100);
            var geminiId = doc["idNumber"]?.GetValue<string?>()?.Trim();
            if (geminiId is not null && !(geminiId.Length == 12 && geminiId.All(char.IsDigit)))
            {
                warnings.Add($"Số CCCD đọc được (\"{geminiId}\") không đúng định dạng 12 chữ số — cán bộ cần đối chiếu bản gốc.");
            }

            return new KycIdCardExtraction(
                IdNumber: geminiId,
                FullName: doc["fullName"]?.GetValue<string?>(),
                DateOfBirth: ParseDate(doc["dob"]?.GetValue<string?>()),
                Gender: MapGender(doc["gender"]?.GetValue<string?>()),
                Nationality: doc["nationality"]?.GetValue<string?>(),
                Ethnicity: hasBackPhoto ? doc["ethnicity"]?.GetValue<string?>() : null,
                PermanentAddress: doc["permanentAddress"]?.GetValue<string?>(),
                IdIssuedDate: hasBackPhoto ? ParseDate(doc["idIssuedDate"]?.GetValue<string?>()) : null,
                IdIssuedPlace: hasBackPhoto ? doc["idIssuedPlace"]?.GetValue<string?>() : null,
                ConfidencePercent: confidence,
                NeedsManualVerification: confidence < LowConfidenceThreshold || warnings.Count > 0,
                Warnings: warnings,
                IsAiGenerated: true,
                Summary: $"[AI - Gemini Vision] {VnptEkycClient.ProviderName} không đọc được (chưa cấu hình, hết lượt hoặc không phản hồi), "
                       + $"đã dùng Gemini để đọc {(hasBackPhoto ? "hai mặt" : "mặt trước")} CCCD, độ tin cậy {confidence}%. "
                       + "Vui lòng kiểm tra và sửa lại các trường chưa đúng trước khi nộp hồ sơ.",
                Provider: "Gemini Vision");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to parse Gemini Vision response for CCCD OCR fallback.");
            return null;
        }
    }
    #endregion

    private async Task<(byte[] Bytes, string MimeType)?> TryReadFileAsync(string fileUrl, CancellationToken ct)
    {
        if (!EvidenceFiles.TryParseUrl(fileUrl, out var ownerUserId, out var fileName))
        {
            return null;
        }

        try
        {
            await using var stream = await fileStorage.OpenReadAsync(
                EvidenceFiles.StoragePath(ownerUserId, fileName), ct);
            if (stream is null)
            {
                return null;
            }

            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, ct);
            var mime = EvidenceFiles.ContentTypes.TryGetValue(Path.GetExtension(fileName), out var type)
                ? type
                : "image/jpeg";
            return (buffer.ToArray(), mime);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read uploaded eKYC file {Url}.", fileUrl);
            return null;
        }
    }

    private static KycIdCardExtraction FailedExtraction(string summary) => new(
        null, null, null, null, null, null, null, null, null,
        ConfidencePercent: 0,
        NeedsManualVerification: true,
        Warnings: [summary],
        IsAiGenerated: false,
        Summary: summary,
        Provider: null);

    private static KycLivenessResult FailedLiveness(string summary) => new(
        IsLive: false,
        ScorePercent: null,
        NeedsManualVerification: true,
        Warnings: [summary],
        IsAiGenerated: false,
        Summary: summary,
        Provider: null);

    private static readonly string[] DateFormats = ["dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "dd-MM-yyyy"];

    private static DateOnly? ParseDate(string? value) =>
        value is not null
        && DateOnly.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    private static string? MapGender(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "NAM" or "MALE" => OwnerGenders.Male,
        "NỮ" or "NU" or "FEMALE" => OwnerGenders.Female,
        null or "" => null,
        _ => OwnerGenders.Other,
    };
}
