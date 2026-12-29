using Microsoft.EntityFrameworkCore;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.Models.User;

namespace StreamPlatformBackend.Services
{
    public sealed record NicknameCleanupResult(
        IReadOnlyList<(int UserId, string Old, string New)> Fixed,
        IReadOnlyList<(int UserId, string Nickname)> Conflicts);

    public static class NicknameCleanup
    {
        /// <summary>Trims edge whitespace from stored nicknames. A nickname whose trimmed form is taken stays unchanged.</summary>
        public static async Task<NicknameCleanupResult> TrimStoredAsync(AppDbContext db, CancellationToken cancellationToken = default)
        {
            var all = await db.Users.AsNoTracking()
                .Select(u => new { u.Id, u.Nickname })
                .ToListAsync(cancellationToken);

            var fixedList = new List<(int, string, string)>();
            var conflicts = new List<(int, string)>();
            var dirty = all.Where(u => u.Nickname != u.Nickname.Trim()).OrderBy(u => u.Id).ToList();
            if (dirty.Count == 0)
                return new NicknameCleanupResult(fixedList, conflicts);

            var taken = new HashSet<string>(all.Select(u => u.Nickname.ToLowerInvariant()));
            var now = DateTime.UtcNow;

            foreach (var item in dirty)
            {
                var trimmed = item.Nickname.Trim().ToLowerInvariant();
                if (trimmed.Length == 0 || taken.Contains(trimmed))
                {
                    conflicts.Add((item.Id, item.Nickname));
                    continue;
                }

                var user = await db.Users.FirstAsync(u => u.Id == item.Id, cancellationToken);
                var history = await db.UserNicknameHistories
                    .Where(h => h.UserId == item.Id && h.EndedAt == null)
                    .ToListAsync(cancellationToken);
                foreach (var row in history)
                    row.EndedAt = now;

                db.UserNicknameHistories.Add(new UserNicknameHistory
                {
                    UserId = item.Id,
                    Nickname = trimmed,
                    SetAt = now,
                    EndedAt = null
                });
                user.Nickname = trimmed;
                taken.Add(trimmed);
                fixedList.Add((item.Id, item.Nickname, trimmed));
            }

            if (fixedList.Count > 0)
                await db.SaveChangesAsync(cancellationToken);

            return new NicknameCleanupResult(fixedList, conflicts);
        }
    }
}
