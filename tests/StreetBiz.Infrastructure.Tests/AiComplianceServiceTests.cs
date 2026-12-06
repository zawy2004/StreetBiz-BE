using System.Globalization;
using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StreetBiz.Application.Features.AiAssistance;
using StreetBiz.Application.Features.WardCompliance;
using StreetBiz.Application.Features.WardConfiguration;
using StreetBiz.Infrastructure.Services;

namespace StreetBiz.Infrastructure.Tests;

/// <summary>
/// A prior draft of this service (a) compared a phone number against "declared
/// CCCD", (b) sent a bare image URL inside a text-only Gemini prompt without
/// ever attaching the image, and (c) let the LLM invent Nghi dinh/Dieu/Khoan
/// citations from scratch. These tests guard the fixes for all three.
/// </summary>
public sealed class AiComplianceServiceTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            if (request.Content is not null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }
            return respond(request);
        }
    }

    private static AiComplianceService BuildService(StubHandler handler, string? geminiKey = "test-key")
    {
        var client = new HttpClient(handler);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(geminiKey is null
                ? []
                : new Dictionary<string, string?> { ["AiCompliance:Gemini:ApiKey"] = geminiKey })
            .Build();
        var keyPools = new AiKeyPools(config);
        var geminiVision = new GeminiVisionClient(client, config, NullLogger<GeminiVisionClient>.Instance, keyPools);
        return new AiComplianceService(client, config, NullLogger<AiComplianceService>.Instance, keyPools, geminiVision);
    }

    [Theory]
    // 85% is the line (LowConfidenceThreshold): below it the officer must check the card by eye,
    // even when every field matches; at it, a clean match is not flagged.
    [InlineData(84, true)]
    [InlineData(85, false)]
    [InlineData(99, false)]
    public async Task Low_OCR_confidence_always_sends_the_card_to_manual_verification(int confidence, bool needsManual)
    {
        var service = BuildService(new StubHandler(_ => throw new InvalidOperationException("Comparison is local")));
        var extraction = new AiIdExtractionResult("048095001234", "Nguyễn Văn A", "Hải Châu, Đà Nẵng", confidence, true, "VNPT eKYC");

        var result = await service.CompareDeclaredProfileAsync("Nguyễn Văn A", "048095001234", "Hải Châu, Đà Nẵng", extraction, default);

        result.MatchPercentage.Should().Be(100);
        result.NeedsManualVerification.Should().Be(needsManual);
        result.Discrepancies.Any(d => d.Contains("Độ tin cậy trích xuất thấp")).Should().Be(needsManual);
        result.IsAiGenerated.Should().BeTrue();
    }

    [Fact]
    public async Task A_match_score_below_85_needs_manual_verification_even_at_high_confidence()
    {
        var service = BuildService(new StubHandler(_ => throw new InvalidOperationException("Comparison is local")));
        // The name differs (-40 points): 60% match, under the line, although OCR is 99% sure.
        var extraction = new AiIdExtractionResult("048095001234", "Trần Thị B", "Hải Châu, Đà Nẵng", 99, true, "VNPT eKYC");

        var result = await service.CompareDeclaredProfileAsync("Nguyễn Văn A", "048095001234", "Hải Châu, Đà Nẵng", extraction, default);

        result.MatchPercentage.Should().Be(60);
        result.IsMatch.Should().BeFalse();
        result.NeedsManualVerification.Should().BeTrue();
    }

    [Fact]
    public async Task A_declared_id_number_that_differs_from_the_card_is_flagged_for_the_officer()
    {
        var service = BuildService(new StubHandler(_ => throw new InvalidOperationException("Comparison is local")));
        var extraction = new AiIdExtractionResult("048095001234", "Nguyễn Văn A", "Hải Châu, Đà Nẵng", 99, true, "VNPT eKYC");

        var result = await service.CompareDeclaredProfileAsync("Nguyễn Văn A", "048095009999", "Hải Châu, Đà Nẵng", extraction, default);

        result.MatchPercentage.Should().Be(60);
        result.IsMatch.Should().BeFalse();
        result.NeedsManualVerification.Should().BeTrue();
        result.Discrepancies.Should().ContainSingle(d => d.Contains("048095009999") && d.Contains("048095001234"));
    }

    [Theory]
    [InlineData("048 095 001 234")]
    [InlineData("048-095-001-234")]
    [InlineData(" 048095001234 ")]
    public async Task Spaces_and_dashes_in_the_declared_number_are_not_a_difference(string declared)
    {
        var service = BuildService(new StubHandler(_ => throw new InvalidOperationException("Comparison is local")));
        var extraction = new AiIdExtractionResult("048095001234", "Nguyễn Văn A", "Hải Châu, Đà Nẵng", 99, true, "VNPT eKYC");

        var result = await service.CompareDeclaredProfileAsync("Nguyễn Văn A", declared, "Hải Châu, Đà Nẵng", extraction, default);

        result.MatchPercentage.Should().Be(100);
        result.Discrepancies.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_declaration_with_no_id_number_has_nothing_to_compare_against(string? declared)
    {
        var service = BuildService(new StubHandler(_ => throw new InvalidOperationException("Comparison is local")));
        var extraction = new AiIdExtractionResult("048095001234", "Nguyễn Văn A", "Hải Châu, Đà Nẵng", 99, true, "VNPT eKYC");

        var result = await service.CompareDeclaredProfileAsync("Nguyễn Văn A", declared, "Hải Châu, Đà Nẵng", extraction, default);

        result.MatchPercentage.Should().Be(100);
        result.Discrepancies.Should().BeEmpty();
    }

    [Fact]
    public async Task A_wrong_name_and_a_wrong_number_together_leave_a_very_low_match_with_both_listed()
    {
        var service = BuildService(new StubHandler(_ => throw new InvalidOperationException("Comparison is local")));
        var extraction = new AiIdExtractionResult("048095001234", "Trần Thị B", "Hải Châu, Đà Nẵng", 99, true, "VNPT eKYC");

        var result = await service.CompareDeclaredProfileAsync("Nguyễn Văn A", "048095009999", "Hải Châu, Đà Nẵng", extraction, default);

        result.MatchPercentage.Should().Be(20);
        result.Discrepancies.Should().HaveCount(2);
        result.Summary.Should().Contain("sai lệch");
    }

    [Fact]
    public async Task No_API_key_configured_returns_an_honest_non_AI_result_not_a_guess()
    {
        var handler = new StubHandler(_ => throw new InvalidOperationException("Should never call out with no key configured"));
        var service = BuildService(handler, geminiKey: null);

        var evidence = new[] { new WardEvidenceDto(1, "ID_CARD", "CCCD mặt trước", Inline(Jpeg)) };
        var result = await service.ExtractIdDocumentAsync(evidence, default);

        result.IsAiGenerated.Should().BeFalse();
        result.IdNumber.Should().BeNull("a failed OCR must never fabricate a plausible-looking ID number");
        result.ConfidencePercent.Should().Be(0);
    }

    [Fact]
    public async Task The_newest_front_of_the_card_is_read_not_an_older_replaced_one_and_never_the_back()
    {
        var handler = new StubHandler(_ => Gemini("{}"));
        byte[] back = [0xFF, 0xD8, 1, 1, 1, 1], oldFront = [0xFF, 0xD8, 2, 2, 2, 2], newFront = [0xFF, 0xD8, 3, 3, 3, 3];

        var evidence = new[]
        {
            new WardEvidenceDto(5, "IDENTITY_DOCUMENT_BACK", "CCCD mặt sau", Inline(back)),
            new WardEvidenceDto(3, "IDENTITY_DOCUMENT", "CCCD mặt trước", Inline(oldFront)),
            new WardEvidenceDto(9, "IDENTITY_DOCUMENT", "CCCD mặt trước", Inline(newFront)),
        };
        await BuildService(handler).ExtractIdDocumentAsync(evidence, default);

        handler.LastRequestBody.Should().Contain(Convert.ToBase64String(newFront));
        handler.LastRequestBody.Should().NotContain(Convert.ToBase64String(oldFront)).And.NotContain(Convert.ToBase64String(back));
    }

    [Fact]
    public async Task Vision_call_sends_the_actual_image_bytes_not_just_a_URL_string()
    {
        var imageBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }; // minimal JPEG-ish header
        var handler = new StubHandler(req =>
        {
            // The Gemini call itself.
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"candidates":[{"content":{"parts":[{"text":"{\"detectedEncroachment\":false,\"encroachmentDistanceCm\":0,\"analysis\":\"OK\",\"visualCues\":[]}"}]}}]}
                    """)
            };
        });
        var service = BuildService(handler);

        var result = await service.AnalyzeInspectionPhotoAsync(Inline(imageBytes), 2, 3, default);

        result.IsAiGenerated.Should().BeTrue();
        handler.LastRequestBody.Should().NotBeNull();
        // The critical regression check: the request to Gemini must carry the
        // actual base64 image bytes as inline_data, not merely the photo URL
        // typed into the prompt text.
        handler.LastRequestBody!.Should().Contain("inline_data");
        handler.LastRequestBody!.Should().Contain(Convert.ToBase64String(imageBytes));
    }

    [Theory]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://sqlserver:1433/")]
    [InlineData("https://example.com/photo.jpg")]
    [InlineData("/api/uploads/evidence/1/0123456789abcdef0123456789abcdef.jpg")] // no longer on disk
    public async Task A_link_is_never_fetched_and_an_unreadable_photo_is_not_labelled_AI(string url)
    {
        var service = BuildService(new StubHandler(_ => throw new InvalidOperationException("The server must not call out")));

        var result = await service.AnalyzeInspectionPhotoAsync(url, 2, 3, default);

        result.IsAiGenerated.Should().BeFalse();
        result.Analysis.Should().StartWith("[Hệ thống");
        result.Analysis.Should().NotContain("[AI]");
    }

    [Fact]
    public async Task Legal_draft_never_invents_a_citation_it_only_uses_the_wards_configured_schedule()
    {
        var handler = new StubHandler(_ => throw new InvalidOperationException("Classification must not call an LLM for a small fixed set"));
        var service = BuildService(handler);

        var schedules = new[]
        {
            new PenaltyScheduleItemDto(1, "HYGIENE_LITTERING", "Xả rác", 1500000, "Nghị định 45/2022/NĐ-CP"),
            new PenaltyScheduleItemDto(2, "UNAUTHORIZED_BUSINESS_USE", "Lấn chiếm", 2500000, "Nghị định 168/2024/NĐ-CP"),
        };

        var result = await service.ClassifyAndDraftAsync("Bày bán hàng lấn chiếm ra ngoài vạch sơn quy định", schedules, default);

        result.ViolationType.Should().Be("UNAUTHORIZED_BUSINESS_USE");
        result.LegalBasis.Should().Be("Nghị định 168/2024/NĐ-CP");
        result.SuggestedPenaltyAmount.Should().Be(2500000);
        result.HanhViViPham.Should().Contain("Lấn chiếm");
        result.BienPhapKhacPhuc.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Even_when_Groq_proposes_its_own_citation_text_the_DB_row_wins()
    {
        // Groq is configured and returns a scheduleId plus its own made-up-sounding wording --
        // this must never leak into LegalBasis/SuggestedPenaltyAmount. A prior draft did
        // `legalBasis ?? matched.LegalBasis`, which let the model's own citation text through
        // whenever it returned one at all.
        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.ToString().Contains("groq.com"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {"choices":[{"message":{"content":"{\"scheduleId\":2,\"hanhViViPham\":\"Bay ban lan chiem\",\"bienPhapKhacPhuc\":\"Thu don ngay\"}"}}]}
                        """)
                };
            }
            throw new InvalidOperationException("Unexpected call: " + req.RequestUri);
        });
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AiCompliance:Groq:ApiKey"] = "test-groq-key" })
            .Build();
        var groqKeyPools = new AiKeyPools(config);
        var service = new AiComplianceService(
            new HttpClient(handler), config, NullLogger<AiComplianceService>.Instance, groqKeyPools,
            new GeminiVisionClient(new HttpClient(handler), config, NullLogger<GeminiVisionClient>.Instance, groqKeyPools));

        var schedules = new[]
        {
            new PenaltyScheduleItemDto(1, "HYGIENE_LITTERING", "Xả rác", 1500000, "Nghị định 45/2022/NĐ-CP"),
            new PenaltyScheduleItemDto(2, "UNAUTHORIZED_BUSINESS_USE", "Lấn chiếm", 2500000, "Nghị định 168/2024/NĐ-CP"),
        };

        var result = await service.ClassifyAndDraftAsync("Bày bán hàng lấn chiếm", schedules, default);

        result.IsAiGenerated.Should().BeTrue();
        result.LegalBasis.Should().Be("Nghị định 168/2024/NĐ-CP", "the citation must always be the DB row's, never model output");
        result.SuggestedPenaltyAmount.Should().Be(2500000);
    }

    [Fact]
    public async Task No_schedule_configured_yet_is_reported_honestly_instead_of_guessing_a_law()
    {
        var handler = new StubHandler(_ => throw new InvalidOperationException("Must not call out when there is nothing to classify against"));
        var service = BuildService(handler);

        var result = await service.ClassifyAndDraftAsync("Vi phạm gì đó", Array.Empty<PenaltyScheduleItemDto>(), default);

        result.IsAiGenerated.Should().BeFalse();
        result.LegalBasis.Should().BeNull();
        result.SuggestedPenaltyAmount.Should().BeNull();
    }

    [Fact]
    public void Key_pool_rotation_survives_across_service_instances()
    {
        // AddHttpClient's typed client is Transient -- a new AiComplianceService (and, before
        // the fix, a new inline ApiKeyPool with a reset counter) is created roughly once per
        // request. AiKeyPools must be the Singleton holding rotation state instead, or every
        // request effectively always tries key[0] first and the "3x quota" pooling is fake.
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AiCompliance:Gemini:ApiKeys:0"] = "key-A",
                ["AiCompliance:Gemini:ApiKeys:1"] = "key-B",
                ["AiCompliance:Gemini:ApiKeys:2"] = "key-C",
            })
            .Build();

        // One long-lived AiKeyPools (as DI would provide via AddSingleton<AiKeyPools>()),
        // shared by three separate "request-scoped" AiComplianceService instances.
        var sharedPools = new AiKeyPools(config);
        var handler = new StubHandler(_ => throw new InvalidOperationException("not called"));
        GeminiVisionClient GeminiFor(HttpMessageHandler h) =>
            new(new HttpClient(h), config, NullLogger<GeminiVisionClient>.Instance, sharedPools);
        _ = new AiComplianceService(new HttpClient(handler), config, NullLogger<AiComplianceService>.Instance, sharedPools, GeminiFor(handler));
        _ = new AiComplianceService(new HttpClient(handler), config, NullLogger<AiComplianceService>.Instance, sharedPools, GeminiFor(handler));
        _ = new AiComplianceService(new HttpClient(handler), config, NullLogger<AiComplianceService>.Instance, sharedPools, GeminiFor(handler));

        var firstTriesAcrossThreeRequests = new[]
        {
            sharedPools.Gemini.GetAllKeysInOrder()[0],
            sharedPools.Gemini.GetAllKeysInOrder()[0],
            sharedPools.Gemini.GetAllKeysInOrder()[0],
        };

        firstTriesAcrossThreeRequests.Distinct().Should().HaveCount(3, "three consecutive calls on a shared pool must rotate through all three keys, not repeat key[0]");
    }

    // --- The ward's CCCD check: VNPT eKYC first, Gemini when VNPT gives no reading --------------

    private const string VnptFront = """
        {"message":"IDG-00000000","statusCode":200,"dataSign":"sig","object":{
          "msg":"OK","id":"048095000123","id_probs":"[1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 0.94]",
          "name":"NGUYỄN VĂN A","name_prob":0.98,"recent_location":"12 Lê Duẩn, Hải Châu\nĐà Nẵng","recent_location_prob":0.96,
          "general_warning":[],"tampering":{"is_legal":"yes","warning":[]},
          "checking_result_front":{"recaptured_result":"0","check_photocopied_result":"0","edited_result":"0","corner_cut_result":"0"}}}
        """;

    private const string VnptUploaded = """{"message":"IDG-00000000","object":{"hash":"hash-front"}}""";

    private sealed class FixedClock : StreetBiz.Application.Common.Interfaces.IDateTimeProvider
    {
        public DateTime UtcNow => new(2026, 12, 4, 3, 0, 0, DateTimeKind.Utc);
    }

    /// <summary>A JWT that expires a day after FixedClock's now.</summary>
    private static readonly string VnptAccessToken =
        "eyJhbGciOiJSUzI1NiJ9."
        + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
            $"{{\"exp\":{new DateTimeOffset(new DateTime(2026, 12, 5, 3, 0, 0, DateTimeKind.Utc)).ToUnixTimeSeconds()}}}"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_')
        + ".c2ln";

    private static AiComplianceService VnptAndGemini(StubHandler handler, bool vnptConfigured = true)
    {
        var values = new Dictionary<string, string?> { ["AiCompliance:Gemini:ApiKey"] = "test-gemini-key" };
        if (vnptConfigured)
        {
            values["AiCompliance:Vnpt:TokenId"] = "token-id";
            values["AiCompliance:Vnpt:TokenKey"] = "token-key";
            values["AiCompliance:Vnpt:AccessToken"] = VnptAccessToken;
        }
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var pools = new AiKeyPools(config);
        var vnpt = new VnptEkycClient(new HttpClient(handler), config, new FixedClock(), NullLogger<VnptEkycClient>.Instance);
        return new AiComplianceService(new HttpClient(handler), config, NullLogger<AiComplianceService>.Instance, pools,
            new GeminiVisionClient(new HttpClient(handler), config, NullLogger<GeminiVisionClient>.Instance, pools),
            fileStorage: null, vnptEkyc: vnpt);
    }

    [Fact]
    public async Task VNPT_reads_the_card_front_and_Gemini_is_not_asked()
    {
        var paths = new List<string>();
        var handler = new StubHandler(req =>
        {
            req.RequestUri!.Host.Should().Be("api.idg.vnpt.vn", "Gemini must not be asked when VNPT reads the card");
            paths.Add(req.RequestUri.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(req.RequestUri.AbsolutePath == "/file-service/v1/addFile" ? VnptUploaded : VnptFront),
            };
        });

        var result = await VnptAndGemini(handler).ExtractIdDocumentAsync(IdCard, default);

        paths.Should().Equal("/file-service/v1/addFile", "/ai/v1/ocr/id/front");
        result.IsAiGenerated.Should().BeTrue();
        result.Source.Should().Be("VNPT eKYC");
        result.IdNumber.Should().Be("048095000123");
        result.FullName.Should().Be("NGUYỄN VĂN A");
        result.Address.Should().Be("12 Lê Duẩn, Hải Châu, Đà Nẵng");
        result.ConfidencePercent.Should().Be(98); // mean of VNPT's scores for the number, name and address
        result.TamperingAlert.Should().BeNull();
    }

    [Fact]
    public async Task VNPTs_fraud_signals_reach_the_officer_as_the_tampering_alert()
    {
        var handler = new StubHandler(req => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(req.RequestUri!.AbsolutePath == "/file-service/v1/addFile"
                ? VnptUploaded
                : VnptFront.Replace("\"recaptured_result\":\"0\"", "\"recaptured_result\":\"1\"")),
        });

        var service = VnptAndGemini(handler);
        var extraction = await service.ExtractIdDocumentAsync(IdCard, default);
        var check = await service.CompareDeclaredProfileAsync("Nguyễn Văn A", "048095000123", "Đà Nẵng", extraction, default);

        extraction.TamperingAlert.Should().Contain("chụp lại từ màn hình");
        check.Summary.Should().StartWith("[AI - VNPT eKYC]");
        check.NeedsManualVerification.Should().BeTrue();
        check.IsMatch.Should().BeFalse("a tampering signal never lets the check pass on its own");
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("out-of-quota")]
    [InlineData("no-result")]
    [InlineData("down")]
    [InlineData("throws")]
    [InlineData("not-configured")]
    public async Task Any_VNPT_problem_falls_back_to_Gemini(string problem)
    {
        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.Host == "api.idg.vnpt.vn")
            {
                problem.Should().NotBe("not-configured", "VNPT must not be called without credentials");
                if (req.RequestUri.AbsolutePath == "/file-service/v1/addFile")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(VnptUploaded) };
                }
                return problem switch
                {
                    "refused" => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"message\":\"IDG-00000102\",\"statusCode\":\"400\"}") },
                    "out-of-quota" => new HttpResponseMessage((HttpStatusCode)429) { Content = new StringContent("{}") },
                    "no-result" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"dataSign\":\"sig\",\"logID\":\"1\"}") },
                    "down" => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("down") },
                    _ => throw new HttpRequestException("connection reset"),
                };
            }
            return Gemini("{\"idNumber\":\"048095000111\",\"fullName\":\"LE THI C\",\"address\":\"Da Nang\",\"confidencePercent\":90}");
        });

        var result = await VnptAndGemini(handler, vnptConfigured: problem != "not-configured").ExtractIdDocumentAsync(IdCard, default);

        result.IsAiGenerated.Should().BeTrue();
        result.Source.Should().Be("Gemini Vision");
        result.IdNumber.Should().Be("048095000111");
    }

    private static AiProposalSiteInput ProposalInput(string? photoUrl = null, IReadOnlyList<PlacementIssue>? ruleChecks = null) =>
        new(SlotId: 28, Latitude: 16.06, Longitude: 108.22, WidthMeters: 2m, LengthMeters: 3m,
            ZoneName: "Đường Nguyễn Văn Linh", AvailableFrom: null, AvailableTo: null,
            ProposalPhotoUrl: photoUrl, BoundaryVerified: true, RuleChecks: ruleChecks ?? []);

    [Fact]
    public async Task Proposal_assessment_with_no_gemini_key_is_a_rule_only_fallback_with_no_http_call()
    {
        var handler = new StubHandler(_ => throw new InvalidOperationException("No Gemini key configured -- must not fetch a satellite crop or call Gemini"));
        var service = BuildService(handler, geminiKey: null);

        var result = await service.AssessProposalSiteAsync(ProposalInput(), default);

        result.IsAiGenerated.Should().BeFalse();
        result.UsedSatelliteImage.Should().BeFalse();
        result.Recommendation.Should().Be(ProposalRecommendations.NeedsSurvey);
    }

    [Fact]
    public async Task Proposal_assessment_builds_the_satellite_crop_url_with_invariant_culture_decimals()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("vi-VN"); // uses ',' as the decimal separator
        try
        {
            var handler = new StubHandler(req =>
            {
                if (req.RequestUri!.Host.Contains("arcgisonline"))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound); // fail fast, this test only inspects the URL
                }
                throw new InvalidOperationException("Unexpected call: " + req.RequestUri);
            });
            var service = BuildService(handler);

            await service.AssessProposalSiteAsync(ProposalInput(), default);

            handler.LastRequest.Should().NotBeNull();
            var url = handler.LastRequest!.RequestUri!.ToString();
            url.Should().Contain("bboxSR=4326").And.Contain("size=640,640");
            // The bbox is 4 period-decimal numbers separated by commas: lon,lat,lon,lat. Under
            // vi-VN, FormattableString.Invariant's absence would turn each "108.xxxxxx" into
            // "108,xxxxxx", which this pattern would not match.
            url.Should().MatchRegex(@"bbox=10[78]\.\d+,1[56]\.\d+,10[78]\.\d+,1[56]\.\d+&",
                "coordinates must use '.' as the decimal separator regardless of the thread's current culture");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public async Task Proposal_assessment_skips_a_placeholder_photo_under_2kb_but_still_sends_the_satellite_crop()
    {
        var satelliteBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
        var tinyPhotoBytes = new byte[] { 0xFF, 0xD8 }; // well under the 2 KB floor -- the seed's 1x1 placeholder

        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.Host.Contains("arcgisonline"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(satelliteBytes) { Headers = { ContentType = new("image/jpeg") } }
                };
            }
            // The Gemini Vision call itself.
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"candidates":[{"content":{"parts":[{"text":"{\"estimatedSidewalkWidthMeters\":4.0,\"obstructionLevel\":\"LOW\",\"confidence\":80,\"reasons\":[\"Vỉa hè thông thoáng\"]}"}]}}]}
                    """)
            };
        });
        var service = BuildService(handler);

        var result = await service.AssessProposalSiteAsync(ProposalInput(photoUrl: Inline(tinyPhotoBytes)), default);

        result.UsedSatelliteImage.Should().BeTrue();
        result.UsedProposalPhoto.Should().BeFalse("the placeholder photo is under the usable-size floor");
        handler.LastRequestBody.Should().NotBeNull();
        CountOccurrences(handler.LastRequestBody!, "inline_data").Should().Be(1, "only the satellite crop should have been attached, not the tiny photo");
        result.IsAiGenerated.Should().BeTrue();
        result.Recommendation.Should().Be(ProposalRecommendations.LikelyFeasible);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private static AiComplianceService BuildGroqOnlyService(StubHandler handler, string? groqKey = "test-groq-key")
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(groqKey is null
                ? []
                : new Dictionary<string, string?> { ["AiCompliance:Groq:ApiKey"] = groqKey })
            .Build();
        var keyPools = new AiKeyPools(config);
        var client = new HttpClient(handler);
        return new AiComplianceService(
            client, config, NullLogger<AiComplianceService>.Instance, keyPools,
            new GeminiVisionClient(client, config, NullLogger<GeminiVisionClient>.Instance, keyPools));
    }

    [Fact]
    public async Task Explain_geofence_drift_with_no_groq_key_returns_null_not_a_guess()
    {
        var handler = new StubHandler(_ => throw new InvalidOperationException("No Groq key -- must not call out"));
        var service = BuildGroqOnlyService(handler, groqKey: null);

        var items = new[] { new GeofenceDriftFacts(1, "NVL-01", "Đường Nguyễn Văn Linh", 6, 4, 95, 95, 0, DriftPatterns.ConsistentDirection) };

        (await service.ExplainGeofenceDriftAsync(items, default)).Should().BeNull();
    }

    [Fact]
    public async Task Explain_geofence_drift_batches_every_permit_into_one_call_and_keys_the_result_by_permit_id()
    {
        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.Host.Contains("groq.com"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {"choices":[{"message":{"content":"{\"items\":[{\"permitId\":1,\"explanation\":\"Có thể đã dời về phía Bắc.\"},{\"permitId\":2,\"explanation\":\"Các lần quét rải rác, có thể do GPS.\"}]}"}}]}
                        """)
                };
            }
            throw new InvalidOperationException("Unexpected call: " + req.RequestUri);
        });
        var service = BuildGroqOnlyService(handler);

        var items = new[]
        {
            new GeofenceDriftFacts(1, "NVL-01", "Đường Nguyễn Văn Linh", 6, 4, 95, 95, 0, DriftPatterns.ConsistentDirection),
            new GeofenceDriftFacts(2, "NVL-08", "Đường Nguyễn Văn Linh", 3, 3, 30, null, null, DriftPatterns.Scattered),
        };

        var result = await service.ExplainGeofenceDriftAsync(items, default);

        result.Should().NotBeNull();
        result!.Should().ContainKey(1).WhoseValue.Should().Contain("Bắc");
        result.Should().ContainKey(2).WhoseValue.Should().Contain("rải rác");
    }

    [Fact]
    public async Task Advise_zone_price_without_groq_key_returns_null_so_the_caller_falls_back_to_the_baseline()
    {
        var handler = new StubHandler(_ => throw new InvalidOperationException("No Groq key -- must not call out"));
        var service = BuildGroqOnlyService(handler, groqKey: null);

        var facts = new ZonePriceFacts(
            2, "Đường Hoàng Diệu", 25000, 90, 3, 261, 270, 96.7, 5, 0, 1, 0,
            PriceDirections.Raise, 28000, 20000, 30000, null, null);

        (await service.AdviseZonePriceAsync(facts, default)).Should().BeNull();
    }

    [Fact]
    public async Task Advise_zone_price_parses_the_proposed_price_and_explanation()
    {
        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.Host.Contains("groq.com"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {"choices":[{"message":{"content":"{\"proposedPricePerDay\":29000,\"explanation\":\"Tỉ lệ lấp đầy cao, đề nghị tăng nhẹ.\"}"}}]}
                        """)
                };
            }
            throw new InvalidOperationException("Unexpected call: " + req.RequestUri);
        });
        var service = BuildGroqOnlyService(handler);

        var facts = new ZonePriceFacts(
            2, "Đường Hoàng Diệu", 25000, 90, 3, 261, 270, 96.7, 5, 0, 1, 0,
            PriceDirections.Raise, 28000, 20000, 30000, null, null);

        var advice = await service.AdviseZonePriceAsync(facts, default);

        advice.Should().NotBeNull();
        advice!.ProposedPricePerDay.Should().Be(29000);
        advice.Explanation.Should().Contain("lấp đầy");
    }

    // ---------------- failure paths: every provider problem ends in an honest fallback ----------------

    private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0 };

    private static HttpResponseMessage Image() =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg) { Headers = { ContentType = new("image/jpeg") } } };

    private static string Inline(byte[] image) => "data:image/jpeg;base64," + Convert.ToBase64String(image);

    private static HttpResponseMessage Gemini(string text) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":" +
                System.Text.Json.JsonSerializer.Serialize(text) + "}]}}]}"),
        };

    private static HttpResponseMessage Groq(string content) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"choices\":[{\"message\":{\"content\":" +
                System.Text.Json.JsonSerializer.Serialize(content) + "}}]}"),
        };

    private static readonly WardEvidenceDto[] IdCard = { new(1, "IDENTITY_DOCUMENT", "CCCD", Inline(Jpeg)) };

    [Fact]
    public async Task An_unreadable_Gemini_answer_gives_an_empty_non_AI_extraction()
    {
        var handler = new StubHandler(_ => Gemini("this is not json"));

        var result = await BuildService(handler).ExtractIdDocumentAsync(IdCard, default);

        result.IsAiGenerated.Should().BeFalse();
        result.IdNumber.Should().BeNull();
    }

    [Fact]
    public async Task No_evidence_at_all_gives_an_empty_non_AI_extraction_without_a_call()
    {
        var service = BuildService(new StubHandler(_ => throw new InvalidOperationException("must not call")));

        var result = await service.ExtractIdDocumentAsync(Array.Empty<WardEvidenceDto>(), default);

        result.IsAiGenerated.Should().BeFalse();
        result.ConfidencePercent.Should().Be(0);
    }

    [Fact]
    public async Task A_non_AI_extraction_is_never_scored_as_a_match()
    {
        var service = BuildService(new StubHandler(_ => throw new InvalidOperationException("local")));

        var result = await service.CompareDeclaredProfileAsync("Nguyễn Văn A", "048095001234", "Đà Nẵng",
            new AiIdExtractionResult(null, null, null, 0, false), default);

        result.IsMatch.Should().BeFalse();
        result.NeedsManualVerification.Should().BeTrue();
        result.IsAiGenerated.Should().BeFalse();
    }

    [Theory]
    [InlineData("VNPT eKYC", "[AI - VNPT eKYC]")]
    [InlineData("Gemini Vision", "[AI - Gemini Vision]")]
    [InlineData("Other", "[AI]")]
    public async Task A_malformed_number_and_a_tampering_alert_both_lower_the_score_and_the_source_is_named(string source, string tag)
    {
        var service = BuildService(new StubHandler(_ => throw new InvalidOperationException("local")));
        var extraction = new AiIdExtractionResult("12AB", "Nguyễn Văn A", "Đà Nẵng", 95, true, source, "Ảnh có dấu hiệu chỉnh sửa");

        var result = await service.CompareDeclaredProfileAsync("Nguyễn Văn A", "12AB", "Đà Nẵng", extraction, default);

        result.Discrepancies.Should().Contain(d => d.Contains("12 chữ số"));
        result.Discrepancies.Should().Contain(d => d.Contains("Cảnh báo thị giác"));
        result.MatchPercentage.Should().BeLessThan(85);
        result.NeedsManualVerification.Should().BeTrue();
        result.Summary.Should().StartWith(tag);
    }

    [Fact]
    public async Task An_unreadable_inspection_photo_answer_is_reported_as_not_AI()
    {
        var handler = new StubHandler(_ => Gemini("{broken"));

        var result = await BuildService(handler).AnalyzeInspectionPhotoAsync(Inline(Jpeg), 2, 3, default);

        result.IsAiGenerated.Should().BeFalse();
        result.DetectedEncroachment.Should().BeFalse();
    }

    [Fact]
    public async Task A_readable_inspection_answer_lists_its_visual_cues()
    {
        var handler = new StubHandler(_ => Gemini("{\"detectedEncroachment\":true,\"encroachmentDistanceCm\":40,\"analysis\":\"Lấn 40 cm\",\"visualCues\":[\"Bàn ngoài vạch\",\"\",null]}"));

        var result = await BuildService(handler).AnalyzeInspectionPhotoAsync(Inline(Jpeg), 2, 3, default);

        result.IsAiGenerated.Should().BeTrue();
        result.DetectedEncroachment.Should().BeTrue();
        result.VisualCues.Should().Equal("Bàn ngoài vạch");
    }

    [Theory]
    [InlineData("gemini-garbage")]
    [InlineData("satellite-not-image")]
    [InlineData("satellite-throws")]
    public async Task Proposal_assessment_survives_a_bad_satellite_crop_or_answer(string problem)
    {
        var handler = new StubHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (!url.Contains("googleapis.com"))
            {
                return problem switch
                {
                    "satellite-not-image" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"error\":1}") },
                    "satellite-throws" => throw new HttpRequestException("timeout"),
                    _ => Image(),
                };
            }
            return problem == "gemini-garbage"
                ? Gemini("not json at all")
                : Gemini("{\"feasibility\":\"NEEDS_SURVEY\",\"summary\":\"Cần khảo sát\",\"concerns\":[]}");
        });

        var result = await BuildService(handler).AssessProposalSiteAsync(ProposalInput(), default);

        result.Should().NotBeNull();
        if (problem == "gemini-garbage")
        {
            result.IsAiGenerated.Should().BeFalse();
        }
    }

    [Theory]
    [InlineData("http-error")]
    [InlineData("garbage")]
    public async Task Groq_problems_give_no_drift_explanation_and_no_price_advice(string problem)
    {
        var handler = new StubHandler(_ => problem == "http-error"
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("rate limited") }
            : Groq("not json"));
        var service = BuildGroqOnlyService(handler);
        var drift = new[] { new GeofenceDriftFacts(1, "NVL-01", "Đường Nguyễn Văn Linh", 6, 4, 95, 95, 0, DriftPatterns.ConsistentDirection) };
        var facts = new ZonePriceFacts(2, "Đường Hoàng Diệu", 25000, 90, 3, 261, 270, 96.7, 5, 0, 1, 0,
            PriceDirections.Raise, 28000, 20000, 30000, null, null);

        (await service.ExplainGeofenceDriftAsync(drift, default)).Should().BeNull();
        (await service.AdviseZonePriceAsync(facts, default)).Should().BeNull();
    }

    [Fact]
    public async Task Without_a_Groq_key_an_unmatched_description_drafts_from_the_first_schedule_row()
    {
        var service = BuildGroqOnlyService(new StubHandler(_ => throw new InvalidOperationException("no key")), groqKey: null);
        var schedules = new[] { new PenaltyScheduleItemDto(7, "HYGIENE_LITTERING", "Xả rác", 1500000, "Nghị định 45/2022/NĐ-CP") };

        var result = await service.ClassifyAndDraftAsync("một mô tả không khớp từ khoá nào", schedules, default);

        result.IsAiGenerated.Should().BeFalse();
        result.PenaltyScheduleId.Should().Be(7);
        result.LegalBasis.Should().Be("Nghị định 45/2022/NĐ-CP");
    }

    [Fact]
    public async Task The_vendor_assistant_answers_from_Groq_and_has_a_plain_answer_without_a_key()
    {
        var offline = BuildGroqOnlyService(new StubHandler(_ => throw new InvalidOperationException("no key")), groqKey: null);
        (await offline.AnswerVendorAssistantAsync("Phí thuê ô bao nhiêu?", null, default))
            .Should().Contain("chế độ cơ bản");

        var online = BuildGroqOnlyService(new StubHandler(_ => Groq("Phí thuê ô tuỳ theo tuyến.")));
        (await online.AnswerVendorAssistantAsync("Phí thuê ô bao nhiêu?", "Hộ ở Hải Châu", default))
            .Should().Contain("tuỳ theo tuyến");
    }
}
