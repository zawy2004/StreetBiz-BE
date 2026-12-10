namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

// Bước 8: the vendor ladder (db/StreetBiz_SQL_Server.sql).

public partial class VendorLevelDefinition
{
    public byte level { get; set; }
    public string name { get; set; } = null!;
    public string description { get; set; } = null!;
    public string required_checks { get; set; } = null!;
}

public partial class VendorLevel
{
    public long vendor_id { get; set; }
    public byte current_level { get; set; }
    public DateTime updated_at { get; set; }
}

public partial class LevelEvent
{
    public long id { get; set; }
    public long vendor_id { get; set; }
    public byte from_level { get; set; }
    public byte to_level { get; set; }
    public string reason_code { get; set; } = null!;
    public long? actor_id { get; set; }
    public DateTime created_at { get; set; }
}

public partial class SiteInspection
{
    public long id { get; set; }
    public long vendor_id { get; set; }
    public int ward_unit_id { get; set; }
    public long? location_id { get; set; }
    public long? inspector_id { get; set; }
    public DateTime scheduled_at { get; set; }
    public DateTime? done_at { get; set; }
    public string? result { get; set; }
    public string? checklist { get; set; }
    public string? photos { get; set; }
    public string? note { get; set; }
    public long created_by { get; set; }
    public DateTime created_at { get; set; }
}

public partial class PublicNotice
{
    public long id { get; set; }
    public long vendor_id { get; set; }
    public int ward_unit_id { get; set; }
    public long? inspection_id { get; set; }
    public string content { get; set; } = null!;
    public DateTime starts_at { get; set; }
    public DateTime ends_at { get; set; }
    public int objections_count { get; set; }
    public DateTime created_at { get; set; }
}
