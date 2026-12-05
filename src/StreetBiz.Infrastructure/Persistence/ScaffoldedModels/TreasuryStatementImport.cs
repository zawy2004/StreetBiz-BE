using System;
using System.Collections.Generic;

namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

public partial class TreasuryStatementImport
{
    public long import_id { get; set; }

    public int ward_unit_id { get; set; }

    public string ward_unit_type { get; set; } = null!;

    public string file_name { get; set; } = null!;

    public DateOnly? period_from { get; set; }

    public DateOnly? period_to { get; set; }

    public int line_count { get; set; }

    public int matched_count { get; set; }

    public long imported_by { get; set; }

    public string importer_role { get; set; } = null!;

    public DateTime imported_at { get; set; }

    public virtual ICollection<TreasuryStatementLine> TreasuryStatementLines { get; set; } = new List<TreasuryStatementLine>();
}
