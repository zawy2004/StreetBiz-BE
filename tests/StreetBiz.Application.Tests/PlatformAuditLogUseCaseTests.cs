using FluentAssertions;
using Moq;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.PlatformAdministration;

namespace StreetBiz.Application.Tests;

/// <summary>The audit log page: Vietnam-day range, cleaned filters and a masked actor phone.</summary>
public sealed class PlatformAuditLogUseCaseTests
{
    private readonly Mock<IPlatformAdministrationRepository> repository = new();

    private static Mock<IPlatformAdminContext> AdminContext()
    {
        var actor = new Mock<IPlatformAdminContext>();
        actor.Setup(x => x.RequireAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlatformAdminActor(7, "Admin"));
        return actor;
    }

    [Fact]
    public async Task Days_are_Vietnam_days_filters_are_cleaned_and_the_phone_is_masked()
    {
        AuditLogFilter? sent = null;
        repository.Setup(x => x.ListAuditLogsAsync(It.IsAny<AuditLogFilter>(), 2, 25, It.IsAny<CancellationToken>()))
            .Callback<AuditLogFilter, int, int, CancellationToken>((filter, _, _, _) => sent = filter)
            .ReturnsAsync(new PlatformPage<AuditLogRow>(
                [new AuditLogRow(1, DateTime.UtcNow, 3, "Cán bộ", "0905123456", "WARD_AUTHORITY", "Phường Hải Châu",
                    "SANCTION_DECISION_ISSUED", "Penalty", 9, null)],
                2, 25, 26));

        var result = await new ListAuditLogsQueryHandler(AdminContext().Object, repository.Object).Handle(
            new ListAuditLogsQuery(null, " ward_authority ", "  ", "sanction_decision_issued", " Penalty ", null,
                new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2), false, 2, 25),
            default);

        sent!.ActorRole.Should().Be("WARD_AUTHORITY");
        sent.ActorSearch.Should().BeNull();
        sent.Action.Should().Be("SANCTION_DECISION_ISSUED");
        sent.EntityType.Should().Be("Penalty");
        // 00:00 on 1/12 in Vietnam (UTC+7) up to, not including, 00:00 on 3/12.
        sent.FromUtc.Should().Be(new DateTime(2026, 11, 30, 17, 0, 0, DateTimeKind.Utc));
        sent.ToUtc.Should().Be(new DateTime(2026, 12, 2, 17, 0, 0, DateTimeKind.Utc));
        result.Items.Single().ActorMaskedPhone.Should().Be("090****456");
        result.TotalCount.Should().Be(26);
    }

    [Theory]
    [InlineData("SHOPPER", null, null, 1, 50)]
    [InlineData(null, "2026-12-05", "2026-12-01", 1, 50)]
    [InlineData(null, null, null, 0, 50)]
    [InlineData(null, null, null, 1, 101)]
    public void Bad_filters_are_refused(string? role, string? from, string? to, int page, int pageSize)
    {
        new ListAuditLogsQueryValidator()
            .Validate(new ListAuditLogsQuery(
                null, role, null, null, null, null,
                from is null ? null : DateOnly.Parse(from),
                to is null ? null : DateOnly.Parse(to),
                false, page, pageSize))
            .IsValid.Should().BeFalse();
    }
}
