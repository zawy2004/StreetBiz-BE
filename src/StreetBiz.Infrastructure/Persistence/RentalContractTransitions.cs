using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Domain.RentalContracts;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>The only place that changes contract_status; which changes are allowed is the Domain's rule.</summary>
public static class RentalContractTransitions
{
    /// <summary>Moves the contract to its next status, or throws and leaves it as it was.</summary>
    public static void Apply(this RentalContract contract, ContractAction action) =>
        contract.contract_status = ContractLifecycle.Next(contract.contract_status, action)
            ?? throw new ConflictException(
                "Trạng thái hợp đồng đã thay đổi nên không thực hiện được thao tác này. Vui lòng tải lại trang.");
}
