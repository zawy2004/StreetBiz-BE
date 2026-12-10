using System.Security.Cryptography;

namespace StreetBiz.Application.Common.Security;

/// <summary>Audit actions for the ward officer accounts a platform administrator provisions.</summary>
public static class OfficerAuditActions
{
    public const string Create = "ADM_OFFICER_CREATE";
    public const string Suspend = "ADM_OFFICER_SUSPEND";
    public const string Reactivate = "ADM_OFFICER_REACTIVATE";
    public const string SanctionAuthority = "ADM_OFFICER_SANCTION_AUTHORITY";
    public const string PasswordReset = "ADM_OFFICER_PASSWORD_RESET";
    public const string Functions = "ADM_OFFICER_FUNCTIONS";
}

/// <summary>Order refunds a platform administrator records once the money went back.</summary>
public static class PlatformRefundStatuses
{
    public const string Pending = "PENDING";
    public const string Success = "SUCCESS";
    public const string Failed = "FAILED";

    public static bool IsValid(string value) => value is Pending or Success or Failed;
}

public static class PlatformRefundAuditActions
{
    public const string Marked = "ADM_REFUND_MARKED";
    public const string EntityType = "RefundTransaction";
}

public static class PlatformOperationsMessages
{
    public const string OfficerNotFound = "Không tìm thấy tài khoản cán bộ phường.";
    public const string OfficerConflict = "Tài khoản cán bộ đã thay đổi. Hãy tải lại rồi thử lại.";
    public const string OfficerPhoneTaken = "Số điện thoại này đã có tài khoản.";
    public const string OfficerWardNotFound = "Không tìm thấy phường đã chọn.";
    public const string RefundNotFound = "Không tìm thấy khoản hoàn tiền.";
    public const string RefundConflict = "Khoản hoàn tiền đã được ghi nhận hoặc đã đổi trạng thái. Hãy tải lại rồi thử lại.";
    public const string RefundByHousehold =
        "Đơn này thanh toán qua payOS vào thẳng tài khoản của hộ kinh doanh, nên hộ kinh doanh tự chuyển trả và ghi nhận; quản trị viên chỉ theo dõi.";
}

/// <summary>
/// A one-time password the administrator hands to a new or locked-out officer, who changes it
/// after signing in (Tài khoản → Đổi mật khẩu). It satisfies the sign-up rule (upper, lower,
/// digit, special, 8+), avoids look-alike characters so it can be read out, and comes from a
/// cryptographic source. It is shown once and never stored or logged in clear.
/// </summary>
public static class TemporaryPasswords
{
    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Lower = "abcdefghijkmnpqrstuvwxyz";
    private const string Digits = "23456789";
    private const string Special = "!@#$%*?";
    private const int Length = 12;

    public static string Create()
    {
        var all = Upper + Lower + Digits + Special;
        var chars = new List<char>
        {
            Pick(Upper), Pick(Lower), Pick(Digits), Pick(Special),
        };
        while (chars.Count < Length)
        {
            chars.Add(Pick(all));
        }

        // Fisher-Yates, so the guaranteed classes are not always in the first four places.
        for (var i = chars.Count - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }

        return new string(chars.ToArray());
    }

    private static char Pick(string set) => set[RandomNumberGenerator.GetInt32(set.Length)];
}
