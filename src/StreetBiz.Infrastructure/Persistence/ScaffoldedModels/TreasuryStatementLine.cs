using System;
using System.Collections.Generic;

namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

public partial class TreasuryStatementLine
{
    public long line_id { get; set; }

    public long import_id { get; set; }

    public int line_no { get; set; }

    public DateOnly? paid_on { get; set; }

    public string? reference { get; set; }

    public string? decision_number { get; set; }

    public decimal amount { get; set; }

    public string? payer_name { get; set; }

    public long? matched_penalty_id { get; set; }

    public virtual TreasuryStatementImport import { get; set; } = null!;
}
