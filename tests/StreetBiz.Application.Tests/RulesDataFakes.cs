using Moq;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.Tests;

/// <summary>An IRegistrationRulesData with the defaults a ward without a policy has, and the catalogue codes given.</summary>
internal static class RulesDataFakes
{
    public static Mock<IRegistrationRulesData> Lenient(params BusinessLineCatalogEntry[] catalog)
    {
        var data = new Mock<IRegistrationRulesData>();
        data.Setup(d => d.GetPolicyAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(WardRegistrationPolicy.Default);
        data.Setup(d => d.FindBusinessLinesAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<string> codes, CancellationToken _) =>
                catalog.Where(c => codes.Contains(c.Code)).ToList());
        data.Setup(d => d.SearchBusinessLinesAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(catalog.ToList());
        return data;
    }
}
