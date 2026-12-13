using System;
using System.Collections.Generic;

namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

/// <summary>How one evidence file came in (db/StreetBiz_SQL_Server.sql: EvidenceCaptures, append-only).</summary>
public partial class EvidenceCapture
{
    public long capture_id { get; set; }

    public string file_url { get; set; } = null!;

    public string original_sha256 { get; set; } = null!;

    public string sha256 { get; set; } = null!;

    public long uploaded_by { get; set; }

    public string uploader_role { get; set; } = null!;

    public string capture_method { get; set; } = null!;

    public decimal? latitude { get; set; }

    public decimal? longitude { get; set; }

    public decimal? accuracy_meters { get; set; }

    public DateTime? device_captured_at { get; set; }

    public DateTime received_at { get; set; }
}

/// <summary>A two-step revocation of a slot's permit (db/StreetBiz_SQL_Server.sql: PermitRevocations).</summary>
public partial class PermitRevocation
{
    public long revocation_id { get; set; }

    public long contract_id { get; set; }

    public long permit_id { get; set; }

    public int ward_unit_id { get; set; }

    public string? ward_unit_type { get; set; }

    public string revocation_kind { get; set; } = null!;

    public string grounds { get; set; } = null!;

    public string legal_basis { get; set; } = null!;

    public bool based_on_threshold { get; set; }

    public string revocation_status { get; set; } = null!;

    public long noticed_by { get; set; }

    public string? noticer_role { get; set; }

    public DateTime noticed_at { get; set; }

    public string explanation_method { get; set; } = null!;

    public DateOnly explanation_due_on { get; set; }

    public string? explanation_text { get; set; }

    public DateTime? explained_at { get; set; }

    public string? decision_number { get; set; }

    public long? decided_by { get; set; }

    public string? decider_role { get; set; }

    public DateTime? decided_at { get; set; }

    public string? signer_name { get; set; }

    public string? signer_title { get; set; }

    public string? decision_reasoning { get; set; }

    public DateOnly? effective_on { get; set; }

    public DateOnly? handover_due_on { get; set; }

    public string? urgent_reason { get; set; }

    public int? unused_days { get; set; }

    public decimal? rent_refund_amount { get; set; }

    public decimal? deposit_paid { get; set; }

    public decimal? outstanding_fees { get; set; }

    public DateOnly? deposit_refund_due_on { get; set; }

    public DateTime? rent_refunded_at { get; set; }

    public string? rent_refund_reference { get; set; }

    public long? rent_refunded_by { get; set; }

    public long? closed_by { get; set; }

    public DateTime? closed_at { get; set; }

    public string? close_reason { get; set; }

    public bool? restored { get; set; }

    public DateOnly? last_reminded_on { get; set; }

    public virtual RentalContract contract { get; set; } = null!;

    public virtual DigitalPermit permit { get; set; } = null!;

    public virtual ICollection<SanctionComplaint> SanctionComplaints { get; set; } = new List<SanctionComplaint>();
}

/// <summary>A first complaint against a sanction or revocation decision (db/StreetBiz_SQL_Server.sql: SanctionComplaints).</summary>
public partial class SanctionComplaint
{
    public long complaint_id { get; set; }

    public string target_type { get; set; } = null!;

    public long? penalty_id { get; set; }

    public long? revocation_id { get; set; }

    public long vendor_id { get; set; }

    public long filed_by { get; set; }

    public int ward_unit_id { get; set; }

    public string? ward_unit_type { get; set; }

    public DateOnly decision_date { get; set; }

    public string content { get; set; } = null!;

    public string requested_outcome { get; set; } = null!;

    public decimal? requested_amount { get; set; }

    public string? attachment_urls { get; set; }

    public string complaint_status { get; set; } = null!;

    public DateTime submitted_at { get; set; }

    public DateOnly acceptance_due_on { get; set; }

    public long? accepted_by { get; set; }

    public string? acceptor_role { get; set; }

    public DateTime? accepted_at { get; set; }

    public string? acceptance_note { get; set; }

    public bool is_complex { get; set; }

    public DateOnly? resolution_due_on { get; set; }

    public DateTime? dialogue_at { get; set; }

    public string? dialogue_minutes { get; set; }

    public DateTime? execution_suspended_at { get; set; }

    public string? suspension_decision_number { get; set; }

    public string? outcome { get; set; }

    public string? resolution_decision_number { get; set; }

    public string? resolution_summary { get; set; }

    public decimal? amended_amount { get; set; }

    public long? resolved_by { get; set; }

    public string? resolver_role { get; set; }

    public DateTime? resolved_at { get; set; }

    public string? resolver_name { get; set; }

    public string? resolver_title { get; set; }

    public DateTime? withdrawn_at { get; set; }

    public DateOnly? last_reminded_on { get; set; }

    public virtual Penalty? penalty { get; set; }

    public virtual PermitRevocation? revocation { get; set; }

    public virtual Vendor vendor { get; set; } = null!;
}

/// <summary>A fine given back through the State Treasury (db/StreetBiz_SQL_Server.sql: PenaltyRefunds).</summary>
public partial class PenaltyRefund
{
    public long refund_id { get; set; }

    public long penalty_id { get; set; }

    public long? complaint_id { get; set; }

    public long? payment_transaction_id { get; set; }

    public long vendor_id { get; set; }

    public int ward_unit_id { get; set; }

    public string? ward_unit_type { get; set; }

    public string basis_decision_number { get; set; } = null!;

    public DateTime basis_decided_at { get; set; }

    public decimal fine_amount { get; set; }

    public decimal late_amount { get; set; }

    public string refund_status { get; set; } = null!;

    public string? account_holder { get; set; }

    public string? account_number { get; set; }

    public string? bank_name { get; set; }

    public DateTime? account_submitted_at { get; set; }

    public DateOnly? order_due_on { get; set; }

    public string? order_number { get; set; }

    public DateOnly? order_issued_on { get; set; }

    public long? order_recorded_by { get; set; }

    public string? order_recorder_role { get; set; }

    public string? treasury_reference { get; set; }

    public DateOnly? treasury_refunded_on { get; set; }

    public long? treasury_recorded_by { get; set; }

    public string? treasury_recorder_role { get; set; }

    public DateTime? vendor_confirmed_at { get; set; }

    public DateTime? disputed_at { get; set; }

    public string? dispute_note { get; set; }

    public DateTime created_at { get; set; }

    public DateOnly? last_reminded_on { get; set; }

    public virtual Penalty penalty { get; set; } = null!;

    public virtual SanctionComplaint? complaint { get; set; }
}
