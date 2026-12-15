using System;
using System.Collections.Generic;

namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

public partial class PricingZone
{
    public int zone_id { get; set; }

    public int ward_unit_id { get; set; }

    public string? ward_unit_type { get; set; }

    public string zone_name { get; set; } = null!;

    public decimal price_per_day { get; set; }

    public TimeOnly? available_from { get; set; }

    public TimeOnly? available_to { get; set; }

    public long created_by { get; set; }

    public string? creator_role { get; set; }

    public DateTime created_at { get; set; }

    public string? zone_code { get; set; }

    public string? regulation_ref { get; set; }

    public string? fee_legal_basis { get; set; }

    public string? segment_from { get; set; }

    public string? segment_to { get; set; }

    public DateOnly? application_deadline { get; set; }

    public string price_display_unit { get; set; } = null!;

    public decimal? price_per_month { get; set; }

    public string rental_mode { get; set; } = null!;

    public DateOnly? event_start_date { get; set; }

    public DateOnly? event_end_date { get; set; }

    public decimal? quarter_discount_percent { get; set; }

    public decimal area_half_width_meters { get; set; }

    /// <summary>The zone's own centre line (start to end). Its area is this line plus or minus
    /// area_half_width_meters; every stretch added later lies inside it. Null on a zone made before
    /// it existed: that zone's area is drawn from its stretches.</summary>
    public decimal? area_start_latitude { get; set; }

    public decimal? area_start_longitude { get; set; }

    public decimal? area_end_latitude { get; set; }

    public decimal? area_end_longitude { get; set; }

    public virtual AdministrativeUnit? AdministrativeUnit { get; set; }

    public virtual ICollection<SidewalkSlot> SidewalkSlots { get; set; } = new List<SidewalkSlot>();

    public virtual ICollection<StreetFeature> StreetFeatures { get; set; } = new List<StreetFeature>();

    public virtual ICollection<ZoneFeeComponent> ZoneFeeComponents { get; set; } = new List<ZoneFeeComponent>();

    public virtual ICollection<ZoneStreetSegment> ZoneStreetSegments { get; set; } = new List<ZoneStreetSegment>();

    public virtual UserAccount? UserAccount { get; set; }
}
