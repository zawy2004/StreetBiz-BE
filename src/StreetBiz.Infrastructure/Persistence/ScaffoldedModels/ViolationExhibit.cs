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

    public string condition_note { get; set; } = null!;

    public string hold_ground { get; set; } = null!;

    public bool is_sealed { get; set; }

    public string? unsealed_reason { get; set; }

    public string? photo_url { get; set; }

    public bool held_with_record { get; set; }

    public bool? violator_signed { get; set; }

    public string? witness_name { get; set; }

    public string exhibit_status { get; set; } = null!;

    public DateTime held_at { get; set; }

    public long held_by { get; set; }

    public string holder_role { get; set; } = null!;

    public DateOnly hold_until { get; set; }

    public string? hold_decision_number { get; set; }

    public DateTime? hold_decided_at { get; set; }

    public long? hold_decided_by { get; set; }

    public string hold_decider_role { get; set; } = null!;

    public string? hold_extension_ground { get; set; }

    public string? hold_extension_decision_number { get; set; }

    public string? hold_extension_reason { get; set; }

    public DateTime? resolved_at { get; set; }

    public long? resolved_by { get; set; }

    public string resolver_role { get; set; } = null!;

    public string? resolution_note { get; set; }

    public virtual Violation violation { get; set; } = null!;
}
