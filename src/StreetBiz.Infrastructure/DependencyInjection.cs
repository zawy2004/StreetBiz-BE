using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.VendorKyc;
using StreetBiz.Application.Features.WardCompliance;
using StreetBiz.Application.Features.WardSlots;
using StreetBiz.Infrastructure.Common;
using StreetBiz.Infrastructure.Geocoding;
using StreetBiz.Infrastructure.Identity;
using StreetBiz.Infrastructure.Notifications;
using StreetBiz.Infrastructure.Payments;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.Repositories;
using StreetBiz.Infrastructure.Security;
using StreetBiz.Infrastructure.Services;
using StreetBiz.Infrastructure.Storage;
using StreetBiz.Infrastructure.Services.Chatbot;

namespace StreetBiz.Infrastructure;

public static class DependencyInjection
{
    private const string EnvironmentVariableName = "STREETBIZ_DB_CONNECTION";
    private const string ConnectionStringName = "StreetBizDB";
    private const string LegacyConnectionStringName = "StreetBizDatabase";

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetStreetBizDatabaseConnectionString();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IGeolocation, WardGeolocation>();
        services.AddScoped<WardSlots>();
        services.AddScoped<IWardSlots>(provider => provider.GetRequiredService<WardSlots>());
        services.AddScoped<WardComplianceService>();
        services.AddScoped<IWardComplianceService>(sp => sp.GetRequiredService<WardComplianceService>());
        services.AddScoped<IRegistrationWorkflowService>(sp => sp.GetRequiredService<WardComplianceService>());
        // Failed AI document checks are remembered across requests (see DocumentCheckFailures).
        services.AddSingleton<DocumentCheckFailures>();
        services.AddScoped<StreetBiz.Application.Features.WardConfiguration.IWardConfigurationService, WardConfigurationService>();
        services.AddScoped<StreetBiz.Application.Features.AiAssistance.IAiAssistanceLogs, AiAssistanceLogs>();
        services.AddScoped<StreetBiz.Application.Features.AiAssistance.IWardAiInsights, WardAiInsights>();
        services.AddScoped<StreetBiz.Application.Features.WardFinance.IWardFinanceService, WardFinanceService>();
        services.AddScoped<StreetBiz.Application.Common.Models.IRegistrationDocumentGenerator, Services.Documents.RegistrationDocumentGenerator>();
        services.AddScoped<StreetBiz.Application.Common.Models.IHkdProcedureDocuments, Services.Documents.HkdProcedureDocuments>();
        services.AddSingleton<StreetBiz.Application.Common.Models.IRentalContractDocumentGenerator, Services.Documents.RentalContractDocumentGenerator>();

        // Push: every saved Notifications row is also pushed to the recipient's phones (see
        // Notifications/Push/PushDelivery.cs). The interceptor is a stateless singleton.
        services.Configure<Notifications.Push.PushSettings>(configuration.GetSection(Notifications.Push.PushSettings.SectionName));
        services.AddSingleton<Notifications.Push.PushQueue>();
        services.AddSingleton<StreetBiz.Application.Features.Notifications.IPushQueue>(sp => sp.GetRequiredService<Notifications.Push.PushQueue>());
        // Transactional email (Email/): the same committed notifications, for the few kinds worth a
        // mail, sent in the background to an address the owner verified. Off until Email:Enabled.
        services.Configure<Email.EmailSettings>(configuration.GetSection(Email.EmailSettings.SectionName));
        services.AddSingleton<StreetBiz.Application.Common.Interfaces.IEmailService, Email.SmtpEmailService>();
        services.AddSingleton<Email.NotificationEmailQueue>();
        services.AddSingleton<Email.INotificationEmailQueue>(sp => sp.GetRequiredService<Email.NotificationEmailQueue>());
        services.AddScoped<Email.NotificationEmailComposer>();
        services.AddHostedService<Email.NotificationEmailDispatcher>();
        services.AddScoped<StreetBiz.Application.Features.Account.Email.IAccountEmailService, Email.AccountEmailService>();
        services.Configure<Services.PermitExpiryReminderOptions>(configuration.GetSection(Services.PermitExpiryReminderOptions.SectionName));
        services.AddScoped<Services.PermitExpiryReminderSweeper>();
        services.AddHostedService<Services.PermitExpiryReminderService>();
        services.Configure<Services.PermitSuspensionExpiryOptions>(configuration.GetSection(Services.PermitSuspensionExpiryOptions.SectionName));
        services.AddScoped<Services.PermitSuspensionExpirySweeper>();
        services.AddHostedService<Services.PermitSuspensionExpiryService>();
        // Bước 4: the working calendar from WorkingCalendarHolidays and the daily "Hạn xử lý" reminders.
        services.Configure<Services.RegistrationDueReminderOptions>(configuration.GetSection(Services.RegistrationDueReminderOptions.SectionName));
        services.AddScoped<Services.WorkingCalendarLoader>();
        services.AddScoped<Services.RegistrationDueSweeper>();
        services.AddScoped<Services.FoodSafetyCertificateReminder>();
        services.AddHostedService<Services.RegistrationProcedureService>();
        // Bước 6: the simulated tax registration, the procedure's documents and the public QR lookup.
        services.Configure<Application.Features.TaxRegistration.TaxRegistrationOptions>(
            configuration.GetSection(Application.Features.TaxRegistration.TaxRegistrationOptions.SectionName));
        services.AddScoped<Application.Features.TaxRegistration.ITaxRegistrationGateway, Services.SimulatedTaxRegistrationGateway>();
        services.AddScoped<Application.Features.TaxRegistration.ITaxRegistrationProcessor, Services.TaxRegistrationProcessor>();
        services.AddScoped<Services.Documents.RegistrationOfficialDocuments>();
        services.AddScoped<Application.Features.TaxRegistration.IRegistrationOfficialDocuments>(
            sp => sp.GetRequiredService<Services.Documents.RegistrationOfficialDocuments>());
        services.AddScoped<Application.Features.TaxRegistration.IRegistrationDocumentStore>(
            sp => sp.GetRequiredService<Services.Documents.RegistrationOfficialDocuments>());
        services.AddScoped<Application.Features.TaxRegistration.IPublicHouseholdLookup, Services.PublicHouseholdLookup>();
        // Bước 7: filing for the household head, the authorisation template, food safety.
        services.AddScoped<Application.Features.VendorRegistration.IRegistrationPartiesService, Services.RegistrationPartiesService>();
        // Bước 8: vendor levels 0-5, the feature gates, site inspections, public notices, the daily sweep.
        services.Configure<Application.Features.VendorLevels.VendorLevelOptions>(
            configuration.GetSection(Application.Features.VendorLevels.VendorLevelOptions.SectionName));
        services.AddScoped<Services.VendorLevelFactsReader>();
        services.AddScoped<Application.Features.VendorLevels.IVendorLevelService, Services.VendorLevelService>();
        services.AddScoped<Application.Features.VendorLevels.IWardVendorLevelService, Services.WardVendorLevelService>();
        services.AddScoped<Services.VendorLevelSweeper>();
        services.AddHostedService<Services.VendorLevelJob>();
        // Bước 9: changes, suspension, termination, re-issue and stopping a procedure (Mẫu số 2-6).
        services.AddScoped<Application.Features.RegistrationChanges.IRegistrationChangeService, Services.RegistrationChangeService>();
        services.AddScoped<Services.RegistrationSuspensionSweeper>();
        // Bước 10: audit before/after, personal-data access, signed ID-photo links, consent, retention,
        // the weekly post-audit sample and the ward KPIs.
        services.Configure<Application.Features.DataProtection.PostAuditOptions>(
            configuration.GetSection(Application.Features.DataProtection.PostAuditOptions.SectionName));
        services.Configure<Application.Features.DataProtection.DataRetentionOptions>(
            configuration.GetSection(Application.Features.DataProtection.DataRetentionOptions.SectionName));
        services.AddScoped<Services.AuditTrailInterceptor>();
        services.AddSingleton<Application.Features.DataProtection.IFileLinkSigner, Services.FileLinkSigner>();
        services.AddScoped<Application.Features.DataProtection.IPersonalDataService, Services.PersonalDataService>();
        services.AddScoped<Application.Features.DataProtection.IPostAuditService, Services.PostAuditService>();
        services.AddScoped<Application.Features.DataProtection.IWardKpiService, Services.WardKpiService>();
        services.AddScoped<Services.DataRetention>();
        services.AddScoped<Services.PostAuditSampler>();
        services.AddHostedService<Services.PostAuditJob>();
        services.AddHostedService<Services.TaxRegistrationWorker>();
        services.AddScoped<Services.SanctionComplaintService>();
        services.AddScoped<StreetBiz.Application.Features.SanctionComplaints.ISanctionComplaintService>(provider => provider.GetRequiredService<Services.SanctionComplaintService>());
        services.AddScoped<StreetBiz.Application.Features.SanctionComplaints.ISanctionEvidenceAccess>(provider => provider.GetRequiredService<Services.SanctionComplaintService>());
        services.AddScoped<StreetBiz.Application.Features.SanctionComplaints.IPermitRevocationService, Services.PermitRevocationService>();
        services.AddScoped<StreetBiz.Application.Features.SanctionComplaints.IEvidenceCaptureLog, Services.EvidenceCaptureLog>();
        services.Configure<Services.SanctionDeadlineOptions>(configuration.GetSection(Services.SanctionDeadlineOptions.SectionName));
        services.AddScoped<StreetBiz.Application.Features.SanctionComplaints.ISanctionDeadlineSweeper, Services.SanctionDeadlineSweeper>();
        services.AddHostedService<Services.SanctionDeadlineService>();
        services.AddSingleton<Notifications.Push.NotificationPushInterceptor>();
        services.AddHttpClient<Notifications.Push.ExpoPushSender>(client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddHostedService<Notifications.Push.PushDispatcherService>();
        services.AddScoped<StreetBiz.Application.Features.Notifications.IUserDeviceRepository, Notifications.Push.UserDeviceRepository>();

        services.AddDbContext<StreetBizDbContext>((serviceProvider, options) =>
        {
            options.AddInterceptors(
                serviceProvider.GetRequiredService<Notifications.Push.NotificationPushInterceptor>(),
                serviceProvider.GetRequiredService<Services.AuditTrailInterceptor>());
            options.UseSqlServer(
                connectionString,
                sqlOptions =>
                {
                    sqlOptions.EnableRetryOnFailure();
                });
        });

        services.Configure<JwtSettings>(configuration.GetSection(JwtSettings.SectionName));
        services.Configure<PaymentGatewaySettings>(
            configuration.GetSection(PaymentGatewaySettings.SectionName));

        services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        services.Configure<SmsSettings>(configuration.GetSection(SmsSettings.SectionName));
        services.AddHttpClient<HttpSmsSender>(client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddHttpClient<SpeedSmsSender>(client => client.Timeout = TimeSpan.FromSeconds(15));
        // OTP codes must never reach production logs: the logging sender is Development-only,
        // and any other environment refuses to start without a real provider and an OTP hash key.
        services.AddSingleton<ISmsSender>(sp =>
        {
            var env = sp.GetRequiredService<IHostEnvironment>();
            var sms = sp.GetRequiredService<IOptions<SmsSettings>>().Value;
            var isHttp = string.Equals(sms.Provider, "Http", StringComparison.OrdinalIgnoreCase);
            var isSpeedSms = string.Equals(sms.Provider, "SpeedSms", StringComparison.OrdinalIgnoreCase);

            if (env.IsDevelopment() && !isHttp && !isSpeedSms)
            {
                return ActivatorUtilities.CreateInstance<LoggingSmsSender>(sp);
            }

            if (isSpeedSms)
            {
                if (string.IsNullOrWhiteSpace(sms.ApiKey))
                {
                    throw new InvalidOperationException("Sms:Provider=SpeedSms needs Sms:ApiKey (the SpeedSMS access token).");
                }

                if (sms.SmsType is not ("2" or "3" or "4" or "5" or "6"))
                {
                    throw new InvalidOperationException("Sms:SmsType must be 2, 3, 4, 5 or 6 for SpeedSms.");
                }

                if (sms.SmsType is "3" or "5" && string.IsNullOrWhiteSpace(sms.Sender))
                {
                    throw new InvalidOperationException("Sms:SmsType 3 or 5 needs Sms:Sender (brandname or Android deviceId).");
                }

                return sp.GetRequiredService<SpeedSmsSender>();
            }

            if (!isHttp || string.IsNullOrWhiteSpace(sms.Endpoint))
            {
                throw new InvalidOperationException(
                    "Sms:Provider must be \"SpeedSms\", or \"Http\" with Sms:Endpoint, outside Development.");
            }

            return sp.GetRequiredService<HttpSmsSender>();
        });
        services.AddSingleton<OtpIpGuard>();
        services.AddOptions<OtpSettings>()
            .Bind(configuration.GetSection(OtpSettings.SectionName))
            .PostConfigure<IHostEnvironment>((settings, env) =>
            {
                if (!string.IsNullOrWhiteSpace(settings.HashKey))
                {
                    return;
                }

                if (!env.IsDevelopment())
                {
                    throw new InvalidOperationException("Otp:HashKey must be configured (user-secrets / env var).");
                }

                settings.HashKey = "dev-only-otp-hash-key";
            });
        services.AddFileStorage(configuration);
        services.AddHttpClient(MomoGateway.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient(ZaloPayGateway.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient(PayOsGateway.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<IPaymentGateway, ConfiguredPaymentGateway>();
        // payOS: each household and ward is paid into its own channel; their keys are encrypted at rest.
        services.AddSingleton<ICredentialProtector, AesGcmCredentialProtector>();
        services.AddSingleton<IPayeeChannelGateway, PayOsChannelGateway>();
        services.AddScoped<IPayeeAccountRepository, PayeeAccountRepository>();
        services.AddScoped<IRegistrationFeeRepository, RegistrationFeeRepository>();
        services.AddScoped<IPaymentTransactionRepository, PaymentTransactionRepository>();
        // Fines are paid to the State Treasury: the household's receipt and the ward's check of it.
        services.AddScoped<StreetBiz.Application.Features.PenaltyReceipts.IPenaltyReceiptRepository, PenaltyReceiptRepository>();
        services.AddScoped<StreetBiz.Application.Features.OrderRefunds.IOrderRefundRepository, OrderRefundRepository>();
        services.AddScoped<StreetBiz.Application.Features.PayoutAccounts.IPayoutChangeRequestRepository, PayoutChangeRequestRepository>();
        services.AddScoped<StreetBiz.Application.Features.PenaltyReceipts.ITreasuryReconciliationRepository, TreasuryReconciliationRepository>();
        services.AddSingleton<StreetBiz.Application.Features.PenaltyReceipts.ITreasuryStatementReader, StreetBiz.Infrastructure.Documents.TreasuryStatementReader>();
        services.Configure<AlertSettings>(configuration.GetSection(AlertSettings.SectionName));
        // Short timeout: the alert is sent while payOS/MoMo waits for the callback's answer.
        services.AddHttpClient<IPaymentAlertNotifier, DiscordPaymentAlertNotifier>(
            client => client.Timeout = TimeSpan.FromSeconds(5));
        services.AddSingleton<IRefundGateway, ConfiguredRefundGateway>();

        services.AddScoped<IOtpService, OtpService>();
        services.AddScoped<ISecurityEvents, SecurityEvents>();
        services.AddScoped<IUnitOfWork, StreetBiz.Infrastructure.Persistence.EfUnitOfWork>();
        services.AddScoped<IUserAccountRepository, UserAccountRepository>();
        services.AddScoped<ISessionRepository, SessionRepository>();
        services.AddScoped<IVendorRepository, VendorRepository>();
        services.AddScoped<IBusinessRegistrationRepository, BusinessRegistrationRepository>();
        services.AddScoped<IRegistrationRulesData, RegistrationRulesData>();
        services.AddScoped<IBusinessLocationRepository, BusinessLocationRepository>();
        services.AddScoped<IKycResultRepository, KycResultRepository>();
        services.AddScoped<IAdministrativeUnitRepository, AdministrativeUnitRepository>();
        services.AddScoped<ISidewalkSlotRepository, SidewalkSlotRepository>();
        services.AddScoped<ISidewalkZoneRepository, SidewalkZoneRepository>();
        services.AddScoped<ISlotHoldRepository, SlotHoldRepository>();
        services.AddScoped<IRentalApplicationRepository, RentalApplicationRepository>();
        services.AddScoped<IRentalContractRepository, RentalContractRepository>();
        services.AddScoped<IRenewalRequestRepository, RenewalRequestRepository>();
        services.AddScoped<IDigitalPermitRepository, DigitalPermitRepository>();
        services.AddScoped<IAddressChangeRequestRepository, AddressChangeRequestRepository>();
        services.AddScoped<ISlotTransferRequestRepository, SlotTransferRequestRepository>();
        services.AddScoped<ICommunityVendorRepository, CommunityVendorRepository>();
        services.AddScoped<IChatRepository, ChatRepository>();
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<IPlatformAdministrationRepository, PlatformAdministrationRepository>();
        services.AddScoped<IPlatformReportRepository, PlatformReportRepository>();
        services.AddScoped<IContentReportRepository, ContentReportRepository>();
        services.AddSingleton<IPlatformReportRenderer, Documents.PlatformReportRenderer>();
        services.AddScoped<IFinanceRepository, FinanceRepository>();
        services.AddScoped<IWardReportRepository, WardReportRepository>();
        services.AddScoped<StreetBiz.Application.Features.RegistrationIntegrity.IRegistrationIntegrityReader, RegistrationIntegrityReader>();
        services.AddSingleton<IFinanceDocumentRenderer, Documents.FinanceDocumentRenderer>();
        services.Configure<FeeReminderOptions>(configuration.GetSection(FeeReminderOptions.SectionName));
        services.AddHostedService<FeeReminderHostedService>();

        // Household tax (db/StreetBiz_SQL_Server.sql, section 12).
        services.AddScoped<ITaxRepository, TaxRepository>();
        services.AddSingleton<ITaxDocumentRenderer, Documents.TaxDocumentRenderer>();
        services.Configure<TaxSweepOptions>(configuration.GetSection(TaxSweepOptions.SectionName));
        services.AddHostedService<TaxSweepHostedService>();
        services.Configure<RevenueReminderOptions>(configuration.GetSection(RevenueReminderOptions.SectionName));
        services.AddHostedService<RevenueReminderHostedService>();

        services.AddScoped<CommerceRepository>();
        services.AddScoped<ICommerceRepository>(provider => provider.GetRequiredService<CommerceRepository>());

        // AIP-01..04 and AIB-01: the model only suggests (BR-41); every feature falls back when it is off or down.
        services.AddSingleton<StreetBiz.Application.Features.AiMarketplace.IAiFeatureGate, Services.AiFeatureGate>();
        services.AddScoped<StreetBiz.Application.Features.AiMarketplace.IAiSuggestionClient, Services.GeminiSuggestionClient>();
        services.AddScoped<StreetBiz.Application.Features.AiMarketplace.IAiMarketplaceRepository, AiMarketplaceRepository>();
        services.AddScoped<StreetBiz.Application.Features.AiMarketplace.IVendorReportAssistant, StreetBiz.Application.Features.AiMarketplace.VendorReportAssistant>();
        services.AddSingleton<Services.VendorReportPreprocessor>();
        services.AddSingleton<StreetBiz.Application.Features.AiMarketplace.IVendorReportPreprocessor>(
            provider => provider.GetRequiredService<Services.VendorReportPreprocessor>());
        services.AddHostedService(provider => provider.GetRequiredService<Services.VendorReportPreprocessor>());
        services.AddScoped<IOrderTrackingRepository, OrderTrackingRepository>();
        services.AddScoped<IVendorFinanceRepository, VendorFinanceRepository>();
        services.AddScoped<IWardCollectionRepository, WardCollectionRepository>();
        services.AddScoped<StreetBiz.Application.Features.Commerce.ICommerceManagement, CommerceManagement>();
        services.AddScoped<StreetBiz.Application.Features.FoodSafety.IFoodSafetyService, FoodSafetyService>();
        services.AddScoped<StreetBiz.Application.Features.Commerce.IOrderPaymentTesting, OrderPaymentTesting>();

        services.AddTokenSigningOptions(configuration);
        services.AddSingleton<IPermitTokenService, PermitTokenService>();
        services.AddSingleton<IPermitLinks, PermitLinks>();

        // BUY-07 / WARD-19: the ward's internal target for closing a citizen report (D4: 7 working days).
        var vendorReports = new VendorReportSettings();
        configuration.GetSection(VendorReportSettings.SectionName).Bind(vendorReports);
        if (vendorReports.DueWorkingDays is < 1 or > 60)
        {
            throw new InvalidOperationException("VendorReports:DueWorkingDays must be between 1 and 60.");
        }

        services.AddSingleton(vendorReports);
        services.AddScoped<StreetBiz.Application.Features.VendorReports.IVendorReportDecisions, VendorReportDecisions>();
        services.AddSingleton<IOrderPickupTokenService, OrderPickupTokenService>();

        services.Configure<Sidewalk.SidewalkSettings>(configuration.GetSection(Sidewalk.SidewalkSettings.SectionName));
        services.Configure<Commerce.PickupRangeSettings>(configuration.GetSection(Commerce.PickupRangeSettings.SectionName));
        services.AddSingleton<IPickupRangePolicy, Commerce.PickupRangePolicy>();
        services.AddSingleton<ISidewalkPolicy, Sidewalk.SidewalkPolicy>();

        services.Configure<NominatimSettings>(configuration.GetSection(NominatimSettings.SectionName));
        services.AddMemoryCache();
        services.AddHttpClient<NominatimGeocodingService>((sp, client) =>
        {
            var settings = sp.GetRequiredService<IOptions<NominatimSettings>>().Value;
            client.BaseAddress = new Uri(settings.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
            client.DefaultRequestHeaders.UserAgent.ParseAdd(settings.UserAgent);
        });
        services.AddHttpClient<EsriGeocodingService>(client =>
        {
            client.BaseAddress = new Uri(EsriGeocodingService.BaseUrl);
            client.Timeout = TimeSpan.FromSeconds(8);
        });
        // Interactive search: Esri first (Nominatim is unreachable from the team's network), then
        // Nominatim; stored forward lookups keep Nominatim first. See FallbackGeocodingService.
        services.AddTransient<IGeocodingService, FallbackGeocodingService>();

        // Key comes from configuration (dotnet user-secrets / env var) only --
        // never hardcode AiCompliance:Gemini:ApiKey/Vnpt:*/Groq:ApiKeys in
        // appsettings*.json. A prior draft of this feature did exactly that and
        // leaked live keys twice.
        //
        // AiKeyPools MUST be Singleton: AddHttpClient's typed client is Transient
        // by default (a fresh AiComplianceService per DI resolution, effectively
        // per request), so a key-rotation counter built inline in its constructor
        // would reset every request and never actually round-robin across calls.
        services.AddSingleton<AiKeyPools>();
        services.AddChatbotInfrastructure(configuration);
        // Shared by AiComplianceService and VnptEkycService's Gemini fallback -- see
        // GeminiVisionClient's remarks for why this was pulled out of AiComplianceService.
        services.AddHttpClient<GeminiVisionClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddHttpClient<IAiComplianceService, AiComplianceService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });

        // REG-02 eKYC (CCCD OCR + liveness) and the ward's CCCD check, on VNPT eKYC. Same rule as
        // above: AiCompliance:Vnpt:TokenId / TokenKey / AccessToken come from user-secrets / env
        // vars, never from a checked-in appsettings file. VnptEkycService holds no HttpClient of
        // its own: VNPT goes through VnptEkycClient and Gemini through GeminiVisionClient.
        services.AddHttpClient<VnptEkycClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddTransient<IKycVerificationService, VnptEkycService>();

        // X01 "Kể chuyện là xong": speech to text + extraction for the voice registration interview.
        // Same keys and rotation as the services above (AiKeyPools).
        services.AddHttpClient<StreetBiz.Application.Features.VendorRegistration.AssistTurn.ISpeechToText,
            Services.Voice.GroqWhisperSpeechToText>(client => client.Timeout = TimeSpan.FromSeconds(20));
        services.AddHttpClient<Services.Voice.GroqRegistrationExtractor>(client => client.Timeout = TimeSpan.FromSeconds(20));
        services.AddTransient<Services.Voice.GeminiRegistrationExtractor>();
        services.AddTransient<StreetBiz.Application.Features.VendorRegistration.AssistTurn.IRegistrationExtractor,
            Services.Voice.CompositeRegistrationExtractor>();

        // X01 v2: the same interview as a live conversation, over the chatbot's Gemini Live relay.
        var registrationVoice = new StreetBiz.Application.Features.VendorRegistration.AssistTurn.RegistrationVoiceSettings();
        configuration.GetSection("AiCompliance:VoiceRegistration:Live").Bind(registrationVoice);
        if (registrationVoice.MaxSessionSeconds is < 60 or > 900 || registrationVoice.IdleSeconds is < 20 or > 300
            || registrationVoice.MaxToolCalls is < 5 or > 100 || registrationVoice.EvidenceWaitMs is < 0 or > 3000)
        {
            throw new InvalidOperationException("AiCompliance:VoiceRegistration:Live settings exceed supported limits.");
        }

        services.AddSingleton(registrationVoice);
        services.AddSingleton<StreetBiz.Application.Features.VendorRegistration.AssistTurn.RegistrationVoiceTickets>();
        services.AddScoped<StreetBiz.Application.Features.VendorRegistration.AssistTurn.RegistrationVoiceService>();

        return services;
    }

    /// <summary>
    /// Binds the HMAC keys behind permit QR codes and pickup codes. An empty key still
    /// "signs", so anyone who knows the token format could mint a valid permit or collect
    /// someone else's order; outside Development and Testing the app refuses to start
    /// without a real key instead of running that way silently.
    /// </summary>
    public static IServiceCollection AddTokenSigningOptions(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<PermitSettings>()
            .Bind(configuration.GetSection(PermitSettings.SectionName))
            .PostConfigure<IHostEnvironment>((settings, env) =>
                RequireSigningKey(env, $"{PermitSettings.SectionName}:SigningKey", settings.SigningKey))
            .ValidateOnStart();
        services.AddOptions<OrderPickupSettings>()
            .Bind(configuration.GetSection(OrderPickupSettings.SectionName))
            .PostConfigure<IHostEnvironment>((settings, env) =>
                RequireSigningKey(env, $"{OrderPickupSettings.SectionName}:SigningKey", settings.SigningKey))
            .ValidateOnStart();
        return services;
    }

    /// <summary>HMAC-SHA256 keys shorter than its 32-byte block are weaker than the algorithm.</summary>
    public const int MinimumSigningKeyLength = 32;

    private static void RequireSigningKey(IHostEnvironment env, string name, string? key)
    {
        if (env.IsDevelopment() || env.IsEnvironment("Testing"))
        {
            return;
        }

        if ((key?.Length ?? 0) < MinimumSigningKeyLength)
        {
            throw new InvalidOperationException(
                $"{name} must be set (at least {MinimumSigningKeyLength} characters) outside Development. " +
                "Set it as an App Setting / environment variable, never in appsettings.json.");
        }
    }

    public static string GetStreetBizDatabaseConnectionString(
        this IConfiguration configuration)
    {
        var connectionString =
            Environment.GetEnvironmentVariable(EnvironmentVariableName);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = configuration.GetConnectionString(ConnectionStringName)
                ?? configuration.GetConnectionString(LegacyConnectionStringName);
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Database connection is not configured. Set {EnvironmentVariableName} " +
                $"or ConnectionStrings:{ConnectionStringName} " +
                $"(legacy: ConnectionStrings:{LegacyConnectionStringName}).");
        }

        return connectionString;
    }
}
