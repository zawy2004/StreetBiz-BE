namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

// Bước 9: procedures after the certificate (db/StreetBiz_SQL_Server.sql).

public partial class RegistrationChangeRequest
{
    public long id { get; set; }
    public long registration_id { get; set; }
    public string kind { get; set; } = null!;
    public string payload { get; set; } = null!;
    public string status { get; set; } = null!;
    public int ward_unit_id { get; set; }
    public string? receipt_number { get; set; }
    public DateOnly? due_date { get; set; }
    public long requested_by { get; set; }
    public DateTime created_at { get; set; }
    public DateTime? received_at { get; set; }
    public DateTime? decided_at { get; set; }
    public long? decided_by { get; set; }
    public string? decision_reason { get; set; }
}

public partial class RegistrationHistory
{
    public long id { get; set; }
    public long registration_id { get; set; }
    public long? change_request_id { get; set; }
    public int version { get; set; }
    public string snapshot { get; set; } = null!;
    public long? created_by { get; set; }
    public DateTime created_at { get; set; }
}
