using System;

namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

/// <summary>
/// A household member co-registering the hộ kinh doanh and their capital
/// contribution (Mẫu số 01 Phụ lục II, Thông tư 68/2025/TT-BTC, "Thành viên
/// hộ gia đình cùng góp vốn"). Schema: see
/// db/StreetBiz_SQL_Server.sql.
/// </summary>
public partial class BusinessRegistrationHouseholdMember
{
    public long member_id { get; set; }

    public long registration_id { get; set; }

    public string full_name { get; set; } = null!;

    public DateOnly? date_of_birth { get; set; }

    public string? id_number { get; set; }

    public string? relationship_to_owner { get; set; }

    public decimal? capital_contribution { get; set; }

    public DateTime created_at { get; set; }

    public string? gender { get; set; }

    public string? nationality { get; set; }

    public string? ethnicity { get; set; }

    public string? permanent_address { get; set; }

    public string? current_address { get; set; }

    /// <summary>Mẫu số 1, ghi chú 5: the household head is listed among the members.</summary>
    public bool is_owner { get; set; }

    public virtual BusinessRegistration registration { get; set; } = null!;
}
