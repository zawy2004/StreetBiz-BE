namespace StreetBiz.Domain.RentalContracts;

/// <summary>The statuses a rental contract can have (RentalContracts.contract_status, DB CHECK).</summary>
public static class ContractStatus
{
    public const string Active = "ACTIVE";
    public const string Expired = "EXPIRED";
    public const string Cancelled = "CANCELLED";
    public const string Suspended = "SUSPENDED";
    public const string Revoked = "REVOKED";
}

/// <summary>What can happen to a rental contract after it is signed.</summary>
public enum ContractAction
{
    /// <summary>The ward suspends the permit; the household keeps the slot.</summary>
    Suspend,

    /// <summary>A suspension ends, by the ward or at the end of its term.</summary>
    Reinstate,

    /// <summary>The household gives the slot back early (SIDE-07).</summary>
    Cancel,

    /// <summary>The contract's last day has passed.</summary>
    Expire,

    /// <summary>The ward's revocation decision ends the contract.</summary>
    Revoke,

    /// <summary>A complaint decision annuls the revocation and the household gets the slot back.</summary>
    AnnulRevocation,
}

/// <summary>
/// Which status a rental contract may move to. EXPIRED and CANCELLED are final. Conditions that
/// need other data (debt, dates, who holds the slot, the officer's authority) belong to the caller.
/// </summary>
public static class ContractLifecycle
{
    /// <summary>The status of a newly signed contract.</summary>
    public const string Initial = ContractStatus.Active;

    /// <summary>The status after <paramref name="action"/>, or null when it is not allowed from <paramref name="current"/>.</summary>
    public static string? Next(string current, ContractAction action) => (current, action) switch
    {
        // Repeating a suspension or a reinstatement is allowed: it brings a contract back in line with its permit.
        (ContractStatus.Active or ContractStatus.Suspended, ContractAction.Suspend) => ContractStatus.Suspended,
        (ContractStatus.Active or ContractStatus.Suspended, ContractAction.Reinstate) => ContractStatus.Active,
        (ContractStatus.Active, ContractAction.Cancel) => ContractStatus.Cancelled,
        (ContractStatus.Active or ContractStatus.Suspended, ContractAction.Expire) => ContractStatus.Expired,
        (ContractStatus.Active or ContractStatus.Suspended, ContractAction.Revoke) => ContractStatus.Revoked,
        (ContractStatus.Revoked, ContractAction.AnnulRevocation) => ContractStatus.Active,
        _ => null,
    };

    public static bool CanApply(string current, ContractAction action) => Next(current, action) is not null;
}
