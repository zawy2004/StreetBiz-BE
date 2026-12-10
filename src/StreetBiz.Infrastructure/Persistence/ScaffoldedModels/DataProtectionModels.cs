namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

/// <summary>Bước 10: an officer opened a CCCD photo, a portrait or a full identification number (or the retention job deleted one).</summary>
public partial class PersonalDataAccessLog
{
    public long id { get; set; }

    public long? actor_id { get; set; }

    public long? registration_id { get; set; }

    public string field_or_file { get; set; } = null!;

    public string purpose { get; set; } = null!;

    public string? ip_address { get; set; }

    public DateTime created_at { get; set; }
}

/// <summary>Bước 10: consent to one purpose of processing, under one version of the policy text.</summary>
public partial class ConsentRecord
{
    public long id { get; set; }

    public long account_id { get; set; }

    public string purpose { get; set; } = null!;

    public string consent_text_version { get; set; } = null!;

    public DateTime granted_at { get; set; }

    public DateTime? withdrawn_at { get; set; }
}
