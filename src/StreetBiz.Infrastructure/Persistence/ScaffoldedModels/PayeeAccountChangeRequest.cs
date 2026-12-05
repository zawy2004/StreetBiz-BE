using System;
using System.Collections.Generic;

namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

public partial class PayeeAccountChangeRequest
{
    public long request_id { get; set; }

    public int ward_unit_id { get; set; }

    public string ward_unit_type { get; set; } = null!;

    public string client_id { get; set; } = null!;

    public string api_key_protected { get; set; } = null!;

    public string checksum_key_protected { get; set; } = null!;

    public string? bank_name { get; set; }

    public string? account_number { get; set; }

    public string? account_name { get; set; }

    public string status { get; set; } = null!;

    public long requested_by { get; set; }

    public DateTime requested_at { get; set; }

    public long? decided_by { get; set; }

    public DateTime? decided_at { get; set; }

    public string? decision_note { get; set; }
}
