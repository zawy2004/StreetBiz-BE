using System;

namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

/// <summary>A business line of a registration (Mẫu số 1 mục 4). Schema: see db/StreetBiz_SQL_Server.sql.</summary>
public partial class RegistrationBusinessLine
{
    public long line_id { get; set; }

    public long registration_id { get; set; }

    public string? line_code { get; set; }

    public string line_name { get; set; } = null!;

    public bool is_main { get; set; }

    public DateTime created_at { get; set; }

    public virtual BusinessRegistration registration { get; set; } = null!;
}

/// <summary>A level-4 code of the Hệ thống ngành kinh tế Việt Nam. Schema: see db/StreetBiz_SQL_Server.sql.</summary>
public partial class BusinessLineCatalog
{
    public string code { get; set; } = null!;

    public string name { get; set; } = null!;

    public bool is_conditional { get; set; }

    public bool is_food_related { get; set; }
}

/// <summary>A ward's pilot parameters for household registration. Schema: see db/StreetBiz_SQL_Server.sql.</summary>
public partial class WardRegistrationPolicy
{
    public int ward_unit_id { get; set; }

    public string? ward_unit_type { get; set; }

    public bool enforce_form68 { get; set; }

    public bool allow_presumptive_vat { get; set; }

    public string? forbidden_name_words { get; set; }

    public long? updated_by { get; set; }

    public DateTime updated_at { get; set; }
}
