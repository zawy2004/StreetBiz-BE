using FluentAssertions;
using StreetBiz.Domain.RentalContracts;

namespace StreetBiz.Domain.Tests;

public sealed class ContractLifecycleTests
{
    private static readonly Dictionary<(string From, ContractAction Action), string> Allowed = new()
    {
        [("ACTIVE", ContractAction.Suspend)] = "SUSPENDED",
        [("SUSPENDED", ContractAction.Suspend)] = "SUSPENDED",
        [("SUSPENDED", ContractAction.Reinstate)] = "ACTIVE",
        [("ACTIVE", ContractAction.Reinstate)] = "ACTIVE",
        [("ACTIVE", ContractAction.Cancel)] = "CANCELLED",
        [("ACTIVE", ContractAction.Expire)] = "EXPIRED",
        [("SUSPENDED", ContractAction.Expire)] = "EXPIRED",
        [("ACTIVE", ContractAction.Revoke)] = "REVOKED",
        [("SUSPENDED", ContractAction.Revoke)] = "REVOKED",
        [("REVOKED", ContractAction.AnnulRevocation)] = "ACTIVE",
    };

    public static TheoryData<string, ContractAction> EveryCombination()
    {
        var data = new TheoryData<string, ContractAction>();
        foreach (var status in new[] { "ACTIVE", "EXPIRED", "CANCELLED", "SUSPENDED", "REVOKED" })
        {
            foreach (var action in Enum.GetValues<ContractAction>())
            {
                data.Add(status, action);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryCombination))]
    public void Only_the_listed_transitions_are_allowed(string from, ContractAction action)
    {
        var expected = Allowed.GetValueOrDefault((from, action));

        ContractLifecycle.Next(from, action).Should().Be(expected);
        ContractLifecycle.CanApply(from, action).Should().Be(expected is not null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("active")]
    [InlineData("UNKNOWN")]
    public void An_unknown_status_allows_nothing(string status) =>
        Enum.GetValues<ContractAction>().Should().OnlyContain(a => !ContractLifecycle.CanApply(status, a));

    [Fact]
    public void A_new_contract_starts_active() => ContractLifecycle.Initial.Should().Be("ACTIVE");
}
