using System.Globalization;
using System.Text.Json.Nodes;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// Reads the "object" of a VNPT eKYC CCCD OCR answer (/ai/v1/ocr/id, /ai/v1/ocr/id/front), shared
/// by the vendor wizard (VnptEkycService) and the ward's check (AiComplianceService). Field names
/// are the ones VNPT returned for real cards on 2026-12-04; a field the card does not carry comes
/// back as "-".
/// </summary>
internal static class VnptIdCard
{
    /// <summary>A text field, or null when absent ("-", "N/A" or blank).</summary>
    public static string? Text(JsonNode? node, string key)
    {
        var value = node?[key] is JsonValue v ? v.ToString().Trim() : null;
        return string.IsNullOrWhiteSpace(value) || value == "-" || value.Equals("N/A", StringComparison.OrdinalIgnoreCase)
            ? null
            : value;
    }

    public static bool IsTrue(JsonNode? node) =>
        node is JsonValue v && (v.TryGetValue<bool>(out var b) ? b : v.ToString().Equals("true", StringComparison.OrdinalIgnoreCase));

    public static double? Number(JsonNode? node)
    {
        if (node is not JsonValue v)
        {
            return null;
        }
        if (v.TryGetValue<double>(out var d))
        {
            return d;
        }
        return double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    /// <summary>The address is printed over two lines; VNPT keeps the line break.</summary>
    public static string? Address(JsonNode data) =>
        Text(data, "recent_location") is { } value
            ? string.Join(", ", value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            : null;

    /// <summary>VNPT returns the issuing officer's title as printed on the 2016/2021 cards; the
    /// form expects the authority, written the way applicants and officers already write it.</summary>
    public static string? IssuePlace(JsonNode data)
    {
        if (Text(data, "issue_place") is not { } value)
        {
            return null;
        }

        var flat = string.Join(" ", value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var upper = flat.ToUpperInvariant();
        if (upper.Contains("CẢNH SÁT") && upper.Contains("TRẬT TỰ XÃ HỘI"))
        {
            return "Cục Cảnh sát QLHC về TTXH";
        }
        if (upper.Contains("BỘ CÔNG AN"))
        {
            return "Bộ Công an";
        }
        return flat;
    }

    /// <summary>VNPT's own score (0-1) for one field, or null.</summary>
    public static double? Probability(JsonNode data, string field) => field switch
    {
        // One value per digit, sent as a string ("[1.0, 0.99, ...]") or an array.
        "id" => MeanOf(data["id_probs"]),
        "recent_location" => Number(data["recent_location_prob"]),
        _ => Number(data[$"{field}_prob"]),
    };

    /// <summary>Mean of VNPT's scores over the fields that were read, as a percentage. A field
    /// that was not read does not count: VNPT reports 0 for a field the card does not carry.</summary>
    public static int ConfidencePercent(JsonNode data, params (string Field, string? Value)[] read)
    {
        var scores = read
            .Where(item => item.Value is not null)
            .Select(item => Probability(data, item.Field))
            .Where(score => score is > 0)
            .Select(score => Math.Clamp(score!.Value > 1 ? score.Value / 100 : score.Value, 0, 1))
            .ToList();
        return scores.Count == 0 ? 0 : (int)Math.Round(scores.Average() * 100);
    }

    /// <summary>VNPT's own checks on the card photo, as Vietnamese warnings for the applicant and
    /// the officer. Each one is a reason to look closer, never a rejection (BR-41).</summary>
    public static IEnumerable<string> Warnings(JsonNode data)
    {
        foreach (var item in Strings(data["general_warning"]))
        {
            yield return item;
        }

        if (data["tampering"] is JsonObject tampering)
        {
            if (Text(tampering, "is_legal") == "no")
            {
                yield return "VNPT eKYC cảnh báo ảnh CCCD có dấu hiệu bị chỉnh sửa.";
            }
            foreach (var item in Strings(tampering["warning"]))
            {
                yield return item;
            }
        }

        foreach (var (side, label) in new[] { ("checking_result_front", "mặt trước"), ("checking_result_back", "mặt sau") })
        {
            if (data[side] is not JsonObject check)
            {
                continue;
            }
            if (Text(check, "recaptured_result") == "1")
            {
                yield return $"Ảnh CCCD {label} có dấu hiệu chụp lại từ màn hình.";
            }
            if (Text(check, "check_photocopied_result") == "1")
            {
                yield return $"Ảnh CCCD {label} có dấu hiệu là bản photocopy.";
            }
            if (Text(check, "edited_result") == "1")
            {
                yield return $"Ảnh CCCD {label} có dấu hiệu bị chỉnh sửa.";
            }
            if (Text(check, "corner_cut_result") == "1")
            {
                yield return $"CCCD {label} có dấu hiệu bị cắt góc.";
            }
        }

        if (Text(data, "id_fake_warning") == "yes")
        {
            yield return "Số CCCD trên ảnh có dấu hiệu bị sửa.";
        }
        if (Text(data, "name_fake_warning") == "fake")
        {
            yield return "Họ tên trên ảnh có dấu hiệu bị sửa.";
        }
        if (IsTrue(data["dob_fake_warning"]))
        {
            yield return "Ngày sinh trên ảnh có dấu hiệu bị sửa.";
        }
        if (IsTrue(data["address_fake_warning"]))
        {
            yield return "Địa chỉ trên ảnh có dấu hiệu bị sửa.";
        }
        if (IsTrue(data["issuedate_fake_warning"]))
        {
            yield return "Ngày cấp trên ảnh có dấu hiệu bị sửa.";
        }
        if (Text(data, "corner_warning") == "yes" || Text(data, "back_corner_warning") == "yes")
        {
            yield return "Ảnh chụp bị mất góc thẻ — chụp lại đủ 4 góc CCCD.";
        }
        if (Text(data, "expire_warning") == "yes" || Text(data, "back_expire_warning") == "yes")
        {
            yield return "CCCD có vẻ đã hết hạn — cán bộ cần đối chiếu bản gốc.";
        }
        if (data["match_front_back"] is JsonObject match
            && match.Any(pair => pair.Value is JsonValue v && v.ToString() == "no"))
        {
            yield return "Thông tin mặt trước và mặt sau CCCD không khớp nhau — có thể là hai thẻ khác nhau.";
        }
    }

    private static IEnumerable<string> Strings(JsonNode? node) =>
        node is JsonArray array
            ? array.OfType<JsonValue>().Select(v => v.ToString().Trim()).Where(s => s.Length > 0)
            : [];

    private static double? MeanOf(JsonNode? node)
    {
        IEnumerable<string> items = node switch
        {
            JsonArray array => array.Select(item => item?.ToString() ?? ""),
            JsonValue value => value.ToString().Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries),
            _ => [],
        };
        var values = items
            .Select(item => double.TryParse(item.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : (double?)null)
            .OfType<double>()
            .ToList();
        return values.Count == 0 ? null : values.Average();
    }
}
