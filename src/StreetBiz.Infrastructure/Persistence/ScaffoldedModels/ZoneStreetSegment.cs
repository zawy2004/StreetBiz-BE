using System;
using System.Collections.Generic;

namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

public partial class ZoneStreetSegment
{
    public int segment_id { get; set; }

    public int zone_id { get; set; }

    public decimal start_latitude { get; set; }

    public decimal start_longitude { get; set; }

    public decimal end_latitude { get; set; }

    public decimal end_longitude { get; set; }

    public int? planned_slots_a { get; set; }

    public int? planned_slots_b { get; set; }

    public int sort_order { get; set; }

    public virtual PricingZone zone { get; set; } = null!;
}
