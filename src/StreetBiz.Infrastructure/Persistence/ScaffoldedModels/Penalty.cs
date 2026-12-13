using System;
using System.Collections.Generic;

namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

public partial class Penalty
{
    public long penalty_id { get; set; }

    public long violation_id { get; set; }

    public int penalty_schedule_id { get; set; }

    public decimal amount { get; set; }

    public string penalty_status { get; set; } = null!;

    public string? decision_number { get; set; }

    public string? signer_name { get; set; }

    public string? signer_title { get; set; }

    public DateOnly? payment_due_date { get; set; }

    public string? treasury_account_number { get; set; }

    public string? treasury_account_name { get; set; }

    public string? treasury_bank_name { get; set; }

    public string? relief_decision_number { get; set; }

    public decimal? amount_before_relief { get; set; }

    public string sanction_form { get; set; } = null!;

    public string? warning_reason { get; set; }

    public int? permit_suspension_months { get; set; }

    public string? permit_suspension_reason { get; set; }

    public DateOnly? execution_suspended_on { get; set; }

    public DateTime created_at { get; set; }

    public DateTime? paid_at { get; set; }

    public long? waived_by { get; set; }

    public string? waiver_role { get; set; }

    public string? waiver_reason { get; set; }

    public DateTime? waived_at { get; set; }

    public virtual ICollection<Invoice> Invoices { get; set; } = new List<Invoice>();

    public virtual ICollection<PaymentTransaction> PaymentTransactions { get; set; } = new List<PaymentTransaction>();

    public virtual UserAccount? UserAccount { get; set; }

    public virtual PenaltyFeeSchedule penalty_schedule { get; set; } = null!;

    public virtual Violation violation { get; set; } = null!;
}
