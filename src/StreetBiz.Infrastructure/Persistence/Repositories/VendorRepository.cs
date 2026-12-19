using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

public sealed class VendorRepository(StreetBizDbContext dbContext) : IVendorRepository
{
    public async Task<long?> GetVendorIdByUserAsync(long userId, CancellationToken cancellationToken)
    {
        var vendor = await dbContext.Vendors.AsNoTracking()
            .FirstOrDefaultAsync(v => v.user_id == userId, cancellationToken);
        return vendor?.vendor_id;
    }

    public async Task<long?> GetVendorIdByPhoneAsync(string phoneNumber, CancellationToken cancellationToken)
    {
        // Stored numbers are the local 0-prefixed form (UserAccountRepository); "+84..." is the same subscriber.
        var normalized = AuthValidationRules.NormalizePhone(phoneNumber);
        var vendor = await dbContext.Vendors.AsNoTracking()
            .FirstOrDefaultAsync(v => v.user.phone_number == normalized, cancellationToken);
        return vendor?.vendor_id;
    }
}
