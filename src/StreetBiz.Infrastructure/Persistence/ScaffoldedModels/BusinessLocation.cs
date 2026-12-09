using System;
using System.Collections.Generic;

namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

/// <summary>
/// A place where a household business trades (BR-06): the head office once the household is
/// confirmed, plus any further point of sale the ward of that point approves. Schema: see
/// db/StreetBiz_SQL_Server.sql.
/// </summary>
public partial class BusinessLocation
{
    public long location_id { get; set; }

    public long registration_id { get; set; }

    public string address { get; set; } = null!;

    public int ward_unit_id { get; set; }

    public string? ward_unit_type { get; set; }

    public decimal? latitude { get; set; }

    public decimal? longitude { get; set; }

    /// <summary>LocationStatuses: PENDING | ACTIVE | CLOSED | REJECTED.</summary>
    public string location_status { get; set; } = "PENDING";

    /// <summary>The trụ sở of the registration, created when the household is confirmed.</summary>
    public bool is_head_office { get; set; }

    public long? reviewed_by { get; set; }

    public string? reviewer_role { get; set; }

    public string? review_decision_reason { get; set; }

    public DateTime? reviewed_at { get; set; }

    public DateTime created_at { get; set; }

    public virtual BusinessRegistration registration { get; set; } = null!;

    public virtual ICollection<RentalApplication> RentalApplications { get; set; } = new List<RentalApplication>();

    public virtual ICollection<AddressChangeRequest> AddressChangeRequests { get; set; } = new List<AddressChangeRequest>();
}

/// <summary>
/// BR-06 lock: an identification number held by one live registration. The primary key is the
/// number, so two requests racing to put the same person in two households cannot both commit.
/// </summary>
public partial class RegistrationIdentityClaim
{
    public string id_number { get; set; } = null!;

    public long registration_id { get; set; }

    public DateTime claimed_at { get; set; }

    public virtual BusinessRegistration registration { get; set; } = null!;
}
