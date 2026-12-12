namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

/// <summary>Bước 5: one function (RECEPTION/SPECIALIST/APPROVER) a ward officer holds.</summary>
public partial class WardStaffFunction
{
    public long account_id { get; set; }

    public string function_code { get; set; } = null!;

    public long? assigned_by { get; set; }

    public DateTime assigned_at { get; set; }
}

/// <summary>Bước 5: one step taken on a registration. Append-only (TR_RegistrationReviews_AppendOnly).</summary>
public partial class RegistrationReview
{
    public long review_id { get; set; }

    public long registration_id { get; set; }

    public string step { get; set; } = null!;

    public long officer_id { get; set; }

    public string outcome { get; set; } = null!;

    public string? opinion { get; set; }

    public string? items { get; set; }

    public bool single_officer_decision { get; set; }

    /// <summary>Bước 9: the post-registration request this step belongs to; null = the registration itself.</summary>
    public long? change_request_id { get; set; }

    public DateTime created_at { get; set; }
}

/// <summary>Bước 5: one item the ward asked the vendor to add or correct.</summary>
public partial class SupplementRequest
{
    public long supplement_request_id { get; set; }

    public long registration_id { get; set; }

    public string item_code { get; set; } = null!;

    public string item_label { get; set; } = null!;

    public string? reason { get; set; }

    public long created_by { get; set; }

    public DateTime created_at { get; set; }

    public DateTime? resolved_at { get; set; }
}

/// <summary>Bước 6: the tax office managing a ward's household businesses.</summary>
public partial class WardTaxOffice
{
    public int ward_unit_id { get; set; }

    public string? ward_unit_type { get; set; }

    public string tax_office_name { get; set; } = null!;

    public string? tax_office_address { get; set; }
}

/// <summary>Bước 6: a document the procedure issued, as a stored file.</summary>
public partial class RegistrationDocument
{
    public long document_id { get; set; }

    public long registration_id { get; set; }

    public string kind { get; set; } = null!;

    public string file_format { get; set; } = null!;

    public string document_number { get; set; } = null!;

    public string storage_path { get; set; } = null!;

    public string file_name { get; set; } = null!;

    public int size_bytes { get; set; }

    public DateTime created_at { get; set; }
}
