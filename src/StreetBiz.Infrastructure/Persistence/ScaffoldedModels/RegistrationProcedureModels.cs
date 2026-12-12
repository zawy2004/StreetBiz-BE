namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

/// <summary>Bước 4: a day off (or a weekend day worked in exchange) beyond the built-in public holidays.</summary>
public partial class WorkingCalendarHoliday
{
    public DateOnly calendar_date { get; set; }

    public bool is_working_day { get; set; }

    public string label { get; set; } = null!;

    public long? created_by { get; set; }

    public DateTime created_at { get; set; }
}

/// <summary>Bước 4: the last receipt sequence a ward gave on a day.</summary>
public partial class RegistrationReceiptCounter
{
    public int ward_unit_id { get; set; }

    public DateOnly receipt_day { get; set; }

    public int last_sequence { get; set; }
}
