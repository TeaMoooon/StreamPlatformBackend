namespace StreamPlatformBackend.Services
{
    public sealed class StaffQueueQuery
    {
        public string Status { get; init; } = "open";
        public int Take { get; init; } = 50;
        public DateTime? FromUtc { get; init; }
        public DateTime? ToUtc { get; init; }
        public int? AssigneeUserId { get; init; }
        public int? UserId { get; init; }
        public string? User { get; init; }

        public static bool TryCreate(
            string? status,
            int take,
            DateTime? from,
            DateTime? to,
            int? assigneeUserId,
            int? userId,
            string? user,
            Func<string, bool> isKnownStatus,
            out StaffQueueQuery query,
            out string? error)
        {
            query = new StaffQueueQuery();
            error = null;

            var normalized = string.IsNullOrWhiteSpace(status) ? "open" : status.Trim().ToLowerInvariant();
            if (normalized != "all" && normalized != "open" && !isKnownStatus(normalized))
            {
                error = "Неизвестный статус";
                return false;
            }

            if (from.HasValue && to.HasValue && from.Value > to.Value)
            {
                error = "Дата «с» позже даты «по»";
                return false;
            }

            query = new StaffQueueQuery
            {
                Status = normalized,
                Take = Math.Clamp(take, 1, 200),
                FromUtc = from.HasValue ? DateTime.SpecifyKind(from.Value, DateTimeKind.Utc) : null,
                ToUtc = InclusiveEnd(to),
                AssigneeUserId = assigneeUserId is > 0 ? assigneeUserId : null,
                UserId = userId is > 0 ? userId : null,
                User = string.IsNullOrWhiteSpace(user) ? null : user.Trim()
            };
            return true;
        }

        private static DateTime? InclusiveEnd(DateTime? to)
        {
            if (!to.HasValue)
                return null;
            var value = DateTime.SpecifyKind(to.Value, DateTimeKind.Utc);
            if (value.TimeOfDay == TimeSpan.Zero)
                return value.AddDays(1).AddTicks(-1);
            return value;
        }
    }
}
