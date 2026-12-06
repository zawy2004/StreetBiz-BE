using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Features.Chatbot;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>The assistant's memory of which routes answered which questions (see <see cref="ChatbotLearning"/>).</summary>
public sealed class ChatbotLearningStore(StreetBizDbContext db, TimeProvider clock) : IChatbotLearning
{
    /// <summary>How many learned routes one role's turn reads; the best rated and most recent first.</summary>
    private const int RecallLimit = 500;

    /// <summary>A lesson nobody rated helpful is forgotten after this many days without use.</summary>
    public const int IdleDays = 180;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private static ChatbotLearnedRoute Dto(ChatbotLearnedRouteRecord r) =>
        new(r.learned_route_id, r.role, r.question_key, r.route, r.uses, r.helpful, r.unhelpful, r.updated_at);

    public async Task<IReadOnlyList<ChatbotLearnedRoute>> RecallAsync(string role, CancellationToken ct) =>
        (await db.ChatbotLearnedRoutes.AsNoTracking().Where(r => r.role == role)
            .OrderByDescending(r => r.helpful).ThenByDescending(r => r.updated_at).Take(RecallLimit)
            .ToListAsync(ct)).Select(Dto).ToArray();

    public async Task RecordAsync(string role, string key, string route, int uses, int helpful, int unhelpful, CancellationToken ct)
    {
        if (role.Length > 30 || key.Length is 0 or > 200 || route.Length is 0 or > 80) return;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var now = Now;
            var changed = await db.ChatbotLearnedRoutes.Where(r => r.role == role && r.question_key == key && r.route == route)
                .ExecuteUpdateAsync(p => p
                    .SetProperty(r => r.uses, r => r.uses + uses < 0 ? 0 : r.uses + uses)
                    .SetProperty(r => r.helpful, r => r.helpful + helpful < 0 ? 0 : r.helpful + helpful)
                    .SetProperty(r => r.unhelpful, r => r.unhelpful + unhelpful < 0 ? 0 : r.unhelpful + unhelpful)
                    .SetProperty(r => r.updated_at, now), ct);
            if (changed > 0) return;
            // Nothing to start from: a lesson begins with a use or a rating, never with a correction.
            if (uses <= 0 && helpful <= 0 && unhelpful <= 0) return;
            var record = new ChatbotLearnedRouteRecord
            {
                role = role, question_key = key, route = route, uses = Math.Max(0, uses), helpful = Math.Max(0, helpful),
                unhelpful = Math.Max(0, unhelpful), created_at = now, updated_at = now,
            };
            db.ChatbotLearnedRoutes.Add(record);
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException)
            {
                // Another turn created the same lesson first: add to it instead.
                db.Entry(record).State = EntityState.Detached;
            }
        }
    }

    public async Task<IReadOnlyList<ChatbotLearnedRoute>> ListAsync(string? role, int take, CancellationToken ct) =>
        (await db.ChatbotLearnedRoutes.AsNoTracking().Where(r => role == null || r.role == role)
            .OrderBy(r => r.role).ThenByDescending(r => r.helpful).ThenByDescending(r => r.uses)
            .Take(Math.Clamp(take, 1, 500)).ToListAsync(ct)).Select(Dto).ToArray();

    public async Task<bool> ForgetAsync(long id, CancellationToken ct) =>
        await db.ChatbotLearnedRoutes.Where(r => r.learned_route_id == id).ExecuteDeleteAsync(ct) > 0;

    /// <summary>Forgets lessons idle for <see cref="IdleDays"/> that nobody rated helpful.</summary>
    public static Task<int> ForgetIdleAsync(StreetBizDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now.UtcDateTime.AddDays(-IdleDays);
        return db.ChatbotLearnedRoutes.Where(r => r.updated_at < cutoff && r.helpful == 0).ExecuteDeleteAsync(ct);
    }
}
