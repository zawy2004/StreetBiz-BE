using System.Reflection;
using StreetBiz.API.Controllers;
using StreetBiz.API.Extensions;

namespace StreetBiz.API.Tests;

/// <summary>
/// Writes that change what buyers see on the public storefront and menu must evict the cached
/// marketplace listing, or buyers keep the old menu for up to <see cref="PublicCache.ListingDuration"/>.
/// </summary>
public sealed class PublicCacheEvictionTests
{
    [Fact]
    public void The_wards_food_safety_decision_evicts_the_cached_menus()
    {
        // A passed ATTP file puts its high-risk dishes on sale; a failed or expired one takes them off.
        var decide = typeof(WardFoodSafetyController).GetMethod(nameof(WardFoodSafetyController.Decide))!;

        Assert.Contains(PublicCache.MarketplaceTag, EvictedTags(decide));
    }

    [Fact]
    public void A_sellers_menu_edit_evicts_the_cached_menus()
    {
        var addItem = typeof(SellerStorefrontsController).GetMethod(nameof(SellerStorefrontsController.AddItem))!;

        Assert.Contains(PublicCache.MarketplaceTag, EvictedTags(addItem));
    }

    private static IEnumerable<string> EvictedTags(MethodInfo action) =>
        action.GetCustomAttributes<EvictsPublicCacheAttribute>()
            .Concat(action.DeclaringType!.GetCustomAttributes<EvictsPublicCacheAttribute>())
            .Select(x => x.Tag);
}
