using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;

namespace BonDemo.Services;

public static class PaymentEndpoints
{
    /// <summary>The requests behind the payments page and the notification button.</summary>
    public static void MapPaymentEndpoints(this WebApplication app)
    {
        app.MapPost("/push/subscribe", async (PushDevice device, ClaimsPrincipal user, PushNotifier push) =>
            await push.SaveAsync(user.FindFirstValue(ClaimTypes.NameIdentifier)!, device) ? Results.NoContent() : Results.BadRequest())
            .RequireAuthorization();

        var admin = app.MapGroup("/admin/payments").RequireAuthorization(policy => policy.RequireRole("Admin"));

        admin.MapGet("/{id:int}/photo", (int id, PaymentStore payments, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return payments.FindPhoto(id) is { } photo ? Results.File(photo.Path, photo.Type) : Results.NotFound();
        });

        // [FromForm] also makes ASP.NET Core check the antiforgery token.
        admin.MapPost("/{id:int}", async (int id, [FromForm] bool confirm, PaymentStore payments) =>
        {
            var result = await payments.ReviewAsync(id, confirm) switch
            {
                ReviewResult.AlreadyReviewed => "old",
                ReviewResult.NothingToOrder => "empty",
                ReviewResult.NotEnoughStock => "stock",
                _ => confirm ? "confirmed" : "rejected"
            };
            return Results.LocalRedirect("/admin/payments?result=" + result);
        });
    }
}
