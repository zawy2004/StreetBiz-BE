using System;
using System.Collections.Generic;

namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

public partial class ViolationExhibit
{
    public long exhibit_id { get; set; }

    public long violation_id { get; set; }

    public string description { get; set; } = null!;

    public decimal quantity { get; set; }

    public string unit { get; set; } = null!;

    public string? photo_url { get; set; }

    public string exhibit_status { get; set; } = null!;

    public DateTime held_at { get; set; }

    public long held_by { get; set; }

    public string holder_role { get; set; } = null!;

    public DateTime? resolved_at { get; set; }

    public long? resolved_by { get; set; }

    public string resolver_role { get; set; } = null!;

    public string? resolution_note { get; set; }

    public virtual Violation violation { get; set; } = null!;
}
