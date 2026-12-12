using Microsoft.AspNetCore.Mvc.Filters;
using StreetBiz.Application.Features.VendorLevels;

namespace StreetBiz.API.Filters;

/// <summary>
/// Bước 8: the action needs the caller's vendor level to reach the feature's threshold
/// (VendorLevels:FeatureLevels). Below it: 403 LEVEL-REQUIRED with the checks still missing.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true)]
public sealed class RequireVendorLevelAttribute(string feature) : Attribute, IAsyncActionFilter
{
    public string Feature { get; } = feature;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var levels = context.HttpContext.RequestServices.GetRequiredService<IVendorLevelService>();
        await levels.RequireAsync(Feature, context.HttpContext.RequestAborted);
        await next();
    }
}
