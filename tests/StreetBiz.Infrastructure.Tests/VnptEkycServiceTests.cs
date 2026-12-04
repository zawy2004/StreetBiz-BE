using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.VendorKyc;
using StreetBiz.Infrastructure.Services;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// REG-02 eKYC on VNPT eKYC. The answer shapes below are the ones VNPT returned for real cards and
/// a real selfie on 2026-12-04 (values replaced). What these tests guard:
///   - the mức 1 headers go on every call and the AI endpoints get the uploaded file's hash;
///   - every way VNPT gives no answer (not configured, expired token, 401/403/429/5xx, a 200
///     without a result) lands on Gemini for OCR, and on "not checked" for liveness -- never on
///     "card unreadable" or "not a live person";
///   - VNPT's own warnings reach the applicant and the officer, and nothing is auto-decided.
/// </summary>
public sealed class VnptEkycServiceTests
{
    private static readonly byte[] JpegBytes = [0xFF, 0xD8, 0xFF, 0xE0];
    private static readonly DateTime Now = new(2026, 12, 4, 3, 0, 0, DateTimeKind.Utc);

    private const string FrontUrl = "/api/uploads/evidence/10/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.jpg";
    private const string BackUrl = "/api/uploads/evidence/10/bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb.jpg";
    private const string SelfieUrl = "/api/uploads/evidence/10/cccccccccccccccccccccccccccccccc.jpg";

    private const string TokenId = "token-id-1234";
    private const string TokenKey = "token-key-5678";
    private static readonly string AccessToken = Jwt(Now.AddHours(8));

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(request));
    }

    private sealed class AsyncStubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            respond(request, ct);
    }

    private sealed class StubFileStorage : IFileStorage
    {
        public Task SaveAsync(string relativePath, Stream content, CancellationToken ct) => Task.CompletedTask;

        public Task<Stream?> OpenReadAsync(string relativePath, CancellationToken ct) =>
            Task.FromResult<Stream?>(new MemoryStream(JpegBytes));

        public Task<bool> ExistsAsync(string relativePath, CancellationToken ct) => Task.FromResult(true);

        public Task DeleteAsync(string relativePath, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<StoredFile>> ListAsync(string folder, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<StoredFile>>([]);
    }

    private sealed class FixedClock : IDateTimeProvider
    {
        public DateTime UtcNow => Now;
    }

    /// <summary>Keeps every formatted log line, to prove what never reaches the log.</summary>
    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    private static Dictionary<string, string?> Vnpt(string? accessToken = null) => new()
    {
        ["AiCompliance:Vnpt:TokenId"] = TokenId,
        ["AiCompliance:Vnpt:TokenKey"] = TokenKey,
        ["AiCompliance:Vnpt:AccessToken"] = accessToken ?? AccessToken,
        ["AiCompliance:Gemini:ApiKey"] = "g-key",
    };

    private static VnptEkycService BuildService(
        HttpMessageHandler handler, Dictionary<string, string?> configValues, ListLogger<VnptEkycClient>? clientLog = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(configValues).Build();
        var keyPools = new AiKeyPools(config);
        var client = new HttpClient(handler);
        var vnpt = new VnptEkycClient(
            client, config, new FixedClock(), (ILogger<VnptEkycClient>?)clientLog ?? NullLogger<VnptEkycClient>.Instance);
        var geminiVision = new GeminiVisionClient(client, config, NullLogger<GeminiVisionClient>.Instance, keyPools);
        return new VnptEkycService(vnpt, NullLogger<VnptEkycService>.Instance, new StubFileStorage(), geminiVision);
    }

    private static string Jwt(DateTime expiresAt)
    {
        static string Part(string json) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var exp = new DateTimeOffset(expiresAt).ToUnixTimeSeconds();
        return $"{Part("""{"alg":"RS256"}""")}.{Part($$"""{"client_id":"clientapp","exp":{{exp}}}""")}.c2lnbmF0dXJl";
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Header(HttpRequestMessage req, string header) =>
        req.Headers.TryGetValues(header, out var values) ? values.Single() : "";

    private static string Path(HttpRequestMessage req) => req.RequestUri!.AbsolutePath;

    private static JsonNode Body(HttpRequestMessage req) =>
        JsonNode.Parse(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult())!;

    private static HttpResponseMessage Uploaded(HttpRequestMessage req)
    {
        var title = req.Content is MultipartFormDataContent form
            ? form.First(part => part.Headers.ContentDisposition?.Name?.Trim('"') == "title").ReadAsStringAsync().GetAwaiter().GetResult()
            : "x";
        return Json(HttpStatusCode.OK, $$$"""{"message":"IDG-00000000","object":{"fileName":"{{{title}}}.jpg","hash":"hash-{{{title}}}","title":"{{{title}}}"}}""");
    }

    private static HttpResponseMessage Answer(string obj) =>
        Json(HttpStatusCode.OK, $$"""{"message":"IDG-00000000","object":{{obj}},"dataSign":"sig","dataBase64":"b64","statusCode":200,"challengeCode":"11111"}""");

    private static HttpResponseMessage Refused() =>
        Json(HttpStatusCode.BadRequest, """{"status":"BAD_REQUEST","message":"IDG-00000102","statusCode":"400","errors":["Ảnh không hợp lệ"]}""");

    // A chip CCCD read on both sides, as VNPT answers /ai/v1/ocr/id.
    private const string BothSides = """
        {"msg":"OK","msg_back":"OK","card_type":"CĂN CƯỚC CÔNG DÂN","type_id":2,"back_type_id":3,
         "id":"048095000123","id_probs":"[1.0, 0.99, 1.0, 1.0, 0.98, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0]",
         "name":"NGUYỄN VĂN A","name_prob":0.97,"birth_day":"01/01/1995","birth_day_prob":0.99,
         "gender":"Nam","nationality":"Việt Nam","origin_location":"Hải Châu, Đà Nẵng","origin_location_prob":0.95,
         "recent_location":"12 Lê Duẩn, Hải Châu\nĐà Nẵng","recent_location_prob":0.96,
         "issue_date":"10/07/2021","issue_date_prob":0.98,
         "issue_place":"CỤC TRƯỞNG CỤC CẢNH SÁT\nQUẢN LÝ HÀNH CHÍNH VỀ TRẬT TỰ XÃ HỘI","issue_place_prob":0.97,
         "valid_date":"01/01/2035","general_warning":[],"tampering":{"is_legal":"yes","warning":[]},
         "match_front_back":{"match_sex":"yes","match_bod":"yes","match_id":"yes","match_valid_date":"yes","match_name":"yes"},
         "id_fake_warning":"no","name_fake_warning":"real","dob_fake_warning":false,"address_fake_warning":false,
         "issuedate_fake_warning":false,"corner_warning":"no","back_corner_warning":"no","expire_warning":"no",
         "back_expire_warning":"no","dupplication_warning":false,
         "checking_result_front":{"recaptured_result":"0","check_photocopied_result":"0","edited_result":"0","corner_cut_result":"0"},
         "checking_result_back":{"recaptured_result":"0","check_photocopied_result":"0","edited_result":"0","corner_cut_result":"0"},
         "post_code":"-","new_post_code":"-"}
        """;

    // The same card read on the front only (/ai/v1/ocr/id/front): no back-side fields.
    private const string FrontOnly = """
        {"msg":"OK","type_id":2,"id":"048095000123","id_probs":"[1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0]",
         "name":"NGUYỄN VĂN A","name_prob":0.98,"birth_day":"01/01/1995","birth_day_prob":0.99,"gender":"Nam",
         "nationality":"Việt Nam","recent_location":"12 Lê Duẩn, Hải Châu\nĐà Nẵng","recent_location_prob":0.97,
         "issue_date":"-","issue_place":"-","general_warning":[],"tampering":{"is_legal":"yes","warning":[]},
         "checking_result_front":{"recaptured_result":"0","check_photocopied_result":"0","edited_result":"0","corner_cut_result":"0"}}
        """;

    private const string GeminiOcrOk = """
        {"candidates":[{"content":{"parts":[{"text":"{\"idNumber\":\"048095000123\",\"fullName\":\"NGUYEN VAN A\",\"dob\":\"01/01/1990\",\"gender\":\"Nam\",\"nationality\":\"Việt Nam\",\"permanentAddress\":\"Đà Nẵng\",\"ethnicity\":null,\"idIssuedDate\":null,\"idIssuedPlace\":null,\"confidencePercent\":90,\"warning\":null}"}]}}]}
        """;

    private const string GeminiBothSidesOk = """
        {"candidates":[{"content":{"parts":[{"text":"{\"idNumber\":\"048095000123\",\"fullName\":\"NGUYEN VAN A\",\"dob\":\"01/01/1990\",\"gender\":\"Nam\",\"nationality\":\"Việt Nam\",\"permanentAddress\":\"Đà Nẵng\",\"ethnicity\":\"Kinh\",\"idIssuedDate\":\"01/01/2021\",\"idIssuedPlace\":\"Cục Cảnh sát QLHC về TTXH\",\"confidencePercent\":92,\"warning\":null}"}]}}]}
        """;

    // --- OCR on VNPT ---------------------------------------------------------------------------

    [Fact]
    public async Task Both_sides_are_read_in_one_VNPT_call_with_the_level_1_headers_and_Gemini_is_never_asked()
    {
        var calls = new List<string>();
        JsonNode? ocrBody = null;
        var handler = new StubHandler(req =>
        {
            req.RequestUri!.Host.Should().Be("api.idg.vnpt.vn", "Gemini must not be asked when VNPT reads the card");
            calls.Add(Path(req));
            Header(req, "Authorization").Should().Be($"Bearer {AccessToken}");
            Header(req, "Token-id").Should().Be(TokenId);
            Header(req, "Token-key").Should().Be(TokenKey);
            Header(req, "mac-address").Should().Be("TEST1");
            if (Path(req) == "/file-service/v1/addFile") return Uploaded(req);
            ocrBody = Body(req);
            return Answer(BothSides);
        });

        var result = await BuildService(handler, Vnpt()).ExtractIdCardAsync(FrontUrl, BackUrl, default);

        calls.Should().Equal("/file-service/v1/addFile", "/file-service/v1/addFile", "/ai/v1/ocr/id");
        ocrBody!["img_front"]!.GetValue<string>().Should().Be("hash-cccd-mat-truoc");
        ocrBody["img_back"]!.GetValue<string>().Should().Be("hash-cccd-mat-sau");
        ocrBody["client_session"]!.GetValue<string>().Should().StartWith("SERVER_STREETBIZ_");
        ocrBody["token"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();

        result.IsAiGenerated.Should().BeTrue();
        result.Provider.Should().Be("VNPT eKYC");
        result.Summary.Should().StartWith("[AI - VNPT eKYC]").And.Contain("hai mặt");
        result.IdNumber.Should().Be("048095000123");
        result.FullName.Should().Be("NGUYỄN VĂN A");
        result.DateOfBirth.Should().Be(new DateOnly(1995, 1, 1));
        result.Gender.Should().Be(OwnerGenders.Male);
        result.Nationality.Should().Be("Việt Nam");
        result.PermanentAddress.Should().Be("12 Lê Duẩn, Hải Châu, Đà Nẵng");
        result.IdIssuedDate.Should().Be(new DateOnly(2021, 7, 10));
        result.IdIssuedPlace.Should().Be("Cục Cảnh sát QLHC về TTXH");
        result.Ethnicity.Should().BeNull("the chip CCCD does not print dân tộc and VNPT returns none");
        result.ConfidencePercent.Should().BeInRange(96, 99);
        result.Warnings.Should().BeEmpty();
        result.NeedsManualVerification.Should().BeFalse();
    }

    [Fact]
    public async Task Without_a_back_photo_only_the_front_is_read_and_the_back_fields_are_left_for_the_applicant()
    {
        var calls = new List<string>();
        var handler = new StubHandler(req =>
        {
            calls.Add(Path(req));
            return Path(req) == "/file-service/v1/addFile" ? Uploaded(req) : Answer(FrontOnly);
        });

        var result = await BuildService(handler, Vnpt()).ExtractIdCardAsync(FrontUrl, backFileUrl: null, default);

        calls.Should().Equal("/file-service/v1/addFile", "/ai/v1/ocr/id/front");
        result.IdNumber.Should().Be("048095000123");
        result.IdIssuedDate.Should().BeNull();
        result.IdIssuedPlace.Should().BeNull();
        result.Warnings.Should().ContainSingle(w => w.Contains("Chưa có ảnh mặt sau"));
        result.NeedsManualVerification.Should().BeTrue();
        result.Summary.Should().Contain("mặt trước");
    }

    [Fact]
    public async Task A_refused_pair_is_read_again_from_the_front_and_says_the_back_was_unreadable()
    {
        var calls = new List<string>();
        var handler = new StubHandler(req =>
        {
            calls.Add(Path(req));
            return Path(req) switch
            {
                "/file-service/v1/addFile" => Uploaded(req),
                "/ai/v1/ocr/id" => Refused(),
                _ => Answer(FrontOnly),
            };
        });

        var result = await BuildService(handler, Vnpt()).ExtractIdCardAsync(FrontUrl, BackUrl, default);

        calls.Should().Equal("/file-service/v1/addFile", "/file-service/v1/addFile", "/ai/v1/ocr/id", "/ai/v1/ocr/id/front");
        result.Provider.Should().Be("VNPT eKYC");
        result.IdNumber.Should().Be("048095000123");
        result.IdIssuedPlace.Should().BeNull();
        result.Warnings.Should().ContainSingle(w => w.Contains("Không đọc được ảnh mặt sau"));
    }

    [Fact]
    public async Task A_2024_card_issued_by_the_ministry_is_written_as_Bo_Cong_an()
    {
        var handler = new StubHandler(req => Path(req) == "/file-service/v1/addFile"
            ? Uploaded(req)
            : Answer(BothSides.Replace("CỤC TRƯỞNG CỤC CẢNH SÁT\\nQUẢN LÝ HÀNH CHÍNH VỀ TRẬT TỰ XÃ HỘI", "BỘ CÔNG AN")));

        var result = await BuildService(handler, Vnpt()).ExtractIdCardAsync(FrontUrl, BackUrl, default);

        result.IdIssuedPlace.Should().Be("Bộ Công an");
    }

    [Fact]
    public async Task VNPTs_own_fraud_signals_become_warnings_for_the_officer_and_nothing_is_decided()
    {
        var suspicious = BothSides
            .Replace("\"is_legal\":\"yes\"", "\"is_legal\":\"no\"")
            .Replace("\"match_name\":\"yes\"", "\"match_name\":\"no\"")
            .Replace("\"id_fake_warning\":\"no\"", "\"id_fake_warning\":\"yes\"")
            .Replace(
                "\"checking_result_front\":{\"recaptured_result\":\"0\"",
                "\"checking_result_front\":{\"recaptured_result\":\"1\"")
            .Replace("\"general_warning\":[]", "\"general_warning\":[\"Ảnh bị lóa\"]");
        var handler = new StubHandler(req => Path(req) == "/file-service/v1/addFile" ? Uploaded(req) : Answer(suspicious));

        var result = await BuildService(handler, Vnpt()).ExtractIdCardAsync(FrontUrl, BackUrl, default);

        result.IsAiGenerated.Should().BeTrue();
        result.IdNumber.Should().Be("048095000123", "a warning never blanks the reading: the officer decides");
        result.NeedsManualVerification.Should().BeTrue();
        result.Warnings.Should().Contain("Ảnh bị lóa");
        result.Warnings.Should().Contain(w => w.Contains("bị chỉnh sửa"));
        result.Warnings.Should().Contain(w => w.Contains("chụp lại từ màn hình") && w.Contains("mặt trước"));
        result.Warnings.Should().Contain(w => w.Contains("Số CCCD trên ảnh có dấu hiệu bị sửa"));
        result.Warnings.Should().Contain(w => w.Contains("không khớp nhau"));
    }

    [Fact]
    public async Task A_back_photo_in_the_front_slot_is_pointed_out()
    {
        var backAsFront = """{"msg":"OK","id":"-","name":"-","issue_date":"10/07/2021","issue_date_prob":0.98,"issue_place":"BỘ CÔNG AN"}""";
        var handler = new StubHandler(req => Path(req) == "/file-service/v1/addFile" ? Uploaded(req) : Answer(backAsFront));

        var result = await BuildService(handler, Vnpt()).ExtractIdCardAsync(FrontUrl, backFileUrl: null, default);

        result.IdNumber.Should().BeNull();
        result.Warnings.Should().Contain(w => w.Contains("có vẻ là mặt sau"));
    }

    [Fact]
    public async Task An_id_number_that_is_not_12_digits_is_flagged()
    {
        var handler = new StubHandler(req => Path(req) == "/file-service/v1/addFile"
            ? Uploaded(req)
            : Answer(FrontOnly.Replace("048095000123", "04809500012")));

        var result = await BuildService(handler, Vnpt()).ExtractIdCardAsync(FrontUrl, backFileUrl: null, default);

        result.Warnings.Should().Contain(w => w.Contains("12 chữ số"));
        result.NeedsManualVerification.Should().BeTrue();
    }

    [Fact]
    public async Task The_dashboards_bearer_prefix_on_the_access_token_is_dropped()
    {
        var handler = new StubHandler(req =>
        {
            Header(req, "Authorization").Should().Be($"Bearer {AccessToken}");
            return Path(req) == "/file-service/v1/addFile" ? Uploaded(req) : Answer(FrontOnly);
        });

        var result = await BuildService(handler, Vnpt($"bearer {AccessToken}")).ExtractIdCardAsync(FrontUrl, null, default);

        result.Provider.Should().Be("VNPT eKYC");
    }

    // --- OCR falls back to Gemini --------------------------------------------------------------

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task Any_VNPT_service_problem_hands_the_card_to_Gemini(int status)
    {
        var geminiCalls = 0;
        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.Host.Contains("googleapis.com"))
            {
                geminiCalls++;
                return Json(HttpStatusCode.OK, GeminiBothSidesOk);
            }
            return Json((HttpStatusCode)status, """{"status":"ERROR","message":"Missing request header token-ID"}""");
        });

        var result = await BuildService(handler, Vnpt()).ExtractIdCardAsync(FrontUrl, BackUrl, default);

        geminiCalls.Should().Be(1, "both photos go to Gemini in one call");
        result.Provider.Should().Be("Gemini Vision");
        result.Summary.Should().StartWith("[AI - Gemini Vision]").And.Contain("VNPT eKYC không đọc được");
        result.Ethnicity.Should().Be("Kinh");
        result.IdIssuedPlace.Should().Be("Cục Cảnh sát QLHC về TTXH");
    }

    [Fact]
    public async Task A_200_without_a_result_is_not_mistaken_for_an_empty_card()
    {
        // What VNPT sends to credentials that may not read results (seen with the mức 3 server key).
        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.Host.Contains("googleapis.com")) return Json(HttpStatusCode.OK, GeminiOcrOk);
            return Path(req) == "/file-service/v1/addFile"
                ? Uploaded(req)
                : Json(HttpStatusCode.OK, """{"dataSign":"sig","logID":"log-1"}""");
        });

        var result = await BuildService(handler, Vnpt()).ExtractIdCardAsync(FrontUrl, backFileUrl: null, default);

        result.Provider.Should().Be("Gemini Vision");
        result.IdNumber.Should().Be("048095000123");
    }

    [Fact]
    public async Task A_front_VNPT_refuses_is_still_tried_on_Gemini()
    {
        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.Host.Contains("googleapis.com")) return Json(HttpStatusCode.OK, GeminiOcrOk);
            return Path(req) == "/file-service/v1/addFile" ? Uploaded(req) : Refused();
        });

        var result = await BuildService(handler, Vnpt()).ExtractIdCardAsync(FrontUrl, backFileUrl: null, default);

        result.Provider.Should().Be("Gemini Vision");
    }

    [Fact]
    public async Task Without_VNPT_credentials_VNPT_is_not_called_at_all()
    {
        var handler = new StubHandler(req =>
        {
            req.RequestUri!.Host.Should().Contain("googleapis.com");
            return Json(HttpStatusCode.OK, GeminiOcrOk);
        });

        var result = await BuildService(handler, new Dictionary<string, string?> { ["AiCompliance:Gemini:ApiKey"] = "g-key" })
            .ExtractIdCardAsync(FrontUrl, backFileUrl: null, default);

        result.Provider.Should().Be("Gemini Vision");
    }

    [Fact]
    public async Task An_expired_access_token_skips_VNPT_without_spending_a_request()
    {
        var handler = new StubHandler(req =>
        {
            req.RequestUri!.Host.Should().Contain("googleapis.com", "an expired token must not be sent to VNPT");
            return Json(HttpStatusCode.OK, GeminiOcrOk);
        });

        var result = await BuildService(handler, Vnpt(Jwt(Now.AddMinutes(-1)))).ExtractIdCardAsync(FrontUrl, null, default);

        result.Provider.Should().Be("Gemini Vision");
    }

    [Fact]
    public async Task When_neither_provider_answers_the_applicant_types_the_fields()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.ServiceUnavailable, "{}"));

        var result = await BuildService(handler, Vnpt()).ExtractIdCardAsync(FrontUrl, BackUrl, default);

        result.IsAiGenerated.Should().BeFalse();
        result.Provider.Should().BeNull();
        result.Summary.Should().Be(KycMessages.ProviderUnavailable);
    }

    // --- Liveness ------------------------------------------------------------------------------

    private const string LiveSelfie = """
        {"multiple_faces_details":{"multiple_face_1":false},"gender":"Nam","blur_face":"no","liveness":"success",
         "liveness_msg":"Ảnh khuôn mặt hợp lệ","is_eye_open":"yes","age":30,"blur_face_score":0.1,
         "liveness_prob":0.908,"background_warning":"no"}
        """;

    [Fact]
    public async Task A_live_selfie_is_reported_by_VNPTs_verdict_and_never_compared_with_the_card()
    {
        var calls = new List<string>();
        JsonNode? livenessBody = null;
        var handler = new StubHandler(req =>
        {
            calls.Add(Path(req));
            if (Path(req) == "/file-service/v1/addFile") return Uploaded(req);
            livenessBody = Body(req);
            return Answer(LiveSelfie);
        });

        var result = await BuildService(handler, Vnpt()).CheckLivenessAsync(SelfieUrl, default);

        calls.Should().Equal("/file-service/v1/addFile", "/ai/v1/face/liveness");
        livenessBody!["img"]!.GetValue<string>().Should().Be("hash-chan-dung");
        result.IsLive.Should().BeTrue();
        result.ScorePercent.Should().Be(90.8);
        result.IsAiGenerated.Should().BeTrue();
        result.Provider.Should().Be("VNPT eKYC");
        result.NeedsManualVerification.Should().BeFalse();
        result.Warnings.Should().BeEmpty();
        result.Summary.Should().StartWith("[AI - VNPT eKYC]").And.Contain("không so với ảnh trên CCCD").And.NotContain("%");
    }

    [Fact]
    public async Task A_selfie_VNPT_does_not_accept_as_live_says_why_and_asks_for_a_retake()
    {
        var notLive = LiveSelfie
            .Replace("\"liveness\":\"success\"", "\"liveness\":\"failure\"")
            .Replace("Ảnh khuôn mặt hợp lệ", "Ảnh khuôn mặt không hợp lệ")
            .Replace("\"blur_face\":\"no\"", "\"blur_face\":\"yes\"")
            .Replace("\"multiple_face_1\":false", "\"multiple_face_1\":true")
            // As VNPT really answered for a photo of a CCCD: a high liveness_prob on a failure.
            .Replace("\"liveness_prob\":0.908", "\"liveness_prob\":0.987");
        var handler = new StubHandler(req => Path(req) == "/file-service/v1/addFile" ? Uploaded(req) : Answer(notLive));

        var result = await BuildService(handler, Vnpt()).CheckLivenessAsync(SelfieUrl, default);

        result.IsLive.Should().BeFalse();
        result.IsAiGenerated.Should().BeTrue();
        result.ScorePercent.Should().Be(98.7, "the raw value is kept for the record");
        result.Summary.Should().NotContain("98").And.NotContain("%", "a high number on a failure would mislead the officer");
        result.NeedsManualVerification.Should().BeTrue();
        result.Warnings.Should().Contain("Ảnh khuôn mặt không hợp lệ");
        result.Warnings.Should().Contain(w => w.Contains("bị mờ"));
        result.Warnings.Should().Contain(w => w.Contains("nhiều khuôn mặt"));
        result.Summary.Should().StartWith("[AI - VNPT eKYC] Chưa xác nhận người thật");
    }

    [Theory]
    [InlineData(401)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task Without_an_answer_from_VNPT_liveness_is_not_checked_and_Gemini_is_never_asked(int status)
    {
        var handler = new StubHandler(req =>
        {
            req.RequestUri!.Host.Should().Be("api.idg.vnpt.vn", "a language model must not judge liveness");
            return Path(req) == "/file-service/v1/addFile" ? Uploaded(req) : Json((HttpStatusCode)status, "{}");
        });

        var result = await BuildService(handler, Vnpt()).CheckLivenessAsync(SelfieUrl, default);

        result.IsAiGenerated.Should().BeFalse("nothing was checked, so nothing may be recorded as an AI result");
        result.IsLive.Should().BeFalse();
        result.ScorePercent.Should().BeNull();
        result.Provider.Should().BeNull();
        result.Summary.Should().Be(KycMessages.LivenessUnavailable);
    }

    [Fact]
    public async Task Without_VNPT_credentials_liveness_is_not_checked()
    {
        var handler = new StubHandler(req => throw new InvalidOperationException("No call expected: " + req.RequestUri));

        var result = await BuildService(handler, new Dictionary<string, string?> { ["AiCompliance:Gemini:ApiKey"] = "g-key" })
            .CheckLivenessAsync(SelfieUrl, default);

        result.IsAiGenerated.Should().BeFalse();
        result.Summary.Should().Be(KycMessages.LivenessUnavailable);
    }

    [Fact]
    public async Task A_photo_VNPT_refuses_asks_for_a_clear_single_face()
    {
        var handler = new StubHandler(req => Path(req) == "/file-service/v1/addFile" ? Uploaded(req) : Refused());

        var result = await BuildService(handler, Vnpt()).CheckLivenessAsync(SelfieUrl, default);

        result.IsAiGenerated.Should().BeFalse();
        result.Summary.Should().Be(KycMessages.LivenessPhotoRejected);
    }

    // --- What reaches the log ------------------------------------------------------------------

    [Fact]
    public async Task The_log_never_carries_the_credentials_or_the_citizens_data()
    {
        var log = new ListLogger<VnptEkycClient>();
        var handler = new StubHandler(req => Path(req) switch
        {
            "/file-service/v1/addFile" => Uploaded(req),
            "/ai/v1/ocr/id" => Json(HttpStatusCode.BadRequest,
                """{"status":"BAD_REQUEST","message":"IDG-00000102","statusCode":"400","object":{"id":"048095000123","name":"NGUYỄN VĂN A"}}"""),
            _ => Json(HttpStatusCode.Unauthorized, $$$"""{"message":"bad token {{{AccessToken}}}","object":{"id":"048095000123"}}"""),
        });

        await BuildService(handler, Vnpt(), log).ExtractIdCardAsync(FrontUrl, BackUrl, default);

        log.Lines.Should().NotBeEmpty();
        var text = string.Join("\n", log.Lines);
        text.Should().NotContain("048095000123").And.NotContain("NGUY").And.NotContain(TokenKey).And.NotContain(TokenId);
        text.Should().NotContain(AccessToken.Split('.')[1], "not even inside a provider message that echoes it back");
        text.Should().Contain("IDG-00000102");
    }

    // --- The access token ----------------------------------------------------------------------

    [Fact]
    public void The_expiry_is_read_from_the_tokens_own_exp_claim()
    {
        VnptEkycClient.ExpiresAt(Jwt(Now.AddHours(8))).Should().Be(Now.AddHours(8));
        VnptEkycClient.ExpiresAt("not-a-jwt").Should().BeNull();
        VnptEkycClient.ExpiresAt("a.%%%.c").Should().BeNull();
    }

    // --- Gemini fallback mechanics (unchanged by the switch) -----------------------------------

    private static Dictionary<string, string?> GeminiOnly(params (string Key, string Value)[] extra)
    {
        var values = new Dictionary<string, string?>();
        foreach (var (key, value) in extra)
        {
            values[key] = value;
        }
        return values;
    }

    [Fact]
    public async Task An_overloaded_Gemini_model_goes_straight_to_the_fallback_model_with_the_key_in_a_header()
    {
        var calls = new List<string>();
        var handler = new StubHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            url.Should().NotContain("key=", "the API key must never travel in the URL");
            calls.Add($"{url.Split("/models/")[1].Split(':')[0]}|{Header(req, "x-goog-api-key")}");
            return url.Contains("/models/busy-model:")
                ? Json(HttpStatusCode.ServiceUnavailable, """{"error":{"code":503,"status":"UNAVAILABLE"}}""")
                : Json(HttpStatusCode.OK, GeminiOcrOk);
        });
        var service = BuildService(handler, GeminiOnly(
            ("AiCompliance:Gemini:ApiKeys:0", "g-key-1"),
            ("AiCompliance:Gemini:ApiKeys:1", "g-key-2"),
            ("AiCompliance:Gemini:Model", "busy-model"),
            ("AiCompliance:Gemini:FallbackModels:0", "healthy-model")));

        var result = await service.ExtractIdCardAsync(FrontUrl, backFileUrl: null, default);

        result.Summary.Should().Contain("Gemini");
        // One 503 is enough to leave the busy model: the second key is not tried on it, no sleeping retries.
        calls.Should().HaveCount(2);
        calls[0].Should().StartWith("busy-model|");
        calls[1].Should().StartWith("healthy-model|");
    }

    [Fact]
    public async Task An_out_of_quota_Gemini_key_hands_over_to_the_next_key_on_the_same_model()
    {
        var calls = new List<string>();
        var handler = new StubHandler(req =>
        {
            var key = Header(req, "x-goog-api-key");
            calls.Add(key);
            return key == "g-key-1"
                ? Json((HttpStatusCode)429, """{"error":{"code":429,"status":"RESOURCE_EXHAUSTED"}}""")
                : Json(HttpStatusCode.OK, GeminiOcrOk);
        });
        var service = BuildService(handler, GeminiOnly(
            ("AiCompliance:Gemini:ApiKeys:0", "g-key-1"),
            ("AiCompliance:Gemini:ApiKeys:1", "g-key-2")));

        var result = await service.ExtractIdCardAsync(FrontUrl, backFileUrl: null, default);

        result.Summary.Should().Contain("Gemini");
        calls.Should().BeEquivalentTo(["g-key-1", "g-key-2"]);
    }

    [Fact]
    public async Task A_Gemini_id_number_that_is_not_12_digits_is_flagged()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, GeminiOcrOk.Replace("048095000123", "04809500012")));
        var service = BuildService(handler, GeminiOnly(("AiCompliance:Gemini:ApiKey", "g-key")));

        var result = await service.ExtractIdCardAsync(FrontUrl, backFileUrl: null, default);

        result.Warnings.Should().Contain(w => w.Contains("12 chữ số"));
        result.NeedsManualVerification.Should().BeTrue();
    }

    [Fact]
    public async Task A_hung_Gemini_model_is_left_after_the_attempt_timeout_and_skipped_on_the_next_request()
    {
        var calls = new List<string>();
        var handler = new AsyncStubHandler(async (req, ct) =>
        {
            var model = req.RequestUri!.ToString().Split("/models/")[1].Split(':')[0];
            calls.Add(model);
            if (model == "hung-model")
            {
                await Task.Delay(Timeout.Infinite, ct); // never answers
            }
            return Json(HttpStatusCode.OK, GeminiOcrOk);
        });
        var service = BuildService(handler, GeminiOnly(
            ("AiCompliance:Gemini:ApiKey", "g-key"),
            ("AiCompliance:Gemini:Model", "hung-model"),
            ("AiCompliance:Gemini:FallbackModels:0", "healthy-model"),
            ("AiCompliance:Gemini:AttemptTimeoutSeconds", "1")));

        var first = await service.ExtractIdCardAsync(FrontUrl, backFileUrl: null, default);
        var started = DateTime.UtcNow;
        var second = await service.ExtractIdCardAsync(FrontUrl, backFileUrl: null, default);

        first.Summary.Should().Contain("Gemini");
        second.Summary.Should().Contain("Gemini");
        calls.Should().Equal("hung-model", "healthy-model", "healthy-model"); // the hung model is not retried
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(1));
    }
}
