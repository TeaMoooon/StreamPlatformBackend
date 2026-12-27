using Microsoft.EntityFrameworkCore;
using StreamPlatformBackend.Constants;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.DTO.StaffDTO;
using StreamPlatformBackend.Models;
using StreamPlatformBackend.Models.Enums;
using StreamPlatformBackend.Models.Staff;
using StreamPlatformBackend.Services.NotificationService;
using System.Text.Json;

namespace StreamPlatformBackend.Services
{
    public interface IPlatformAppealService
    {
        Task<(PlatformAppealDto? appeal, string? error)> CreateAsync(int userId, CreatePlatformAppealDto dto);
        Task<List<PlatformAppealDto>> GetMineAsync(int userId);
        Task<(List<PlatformAppealDto>? appeals, string? error)> GetStaffAsync(int actorUserId, string actorRole, StaffQueueQuery query);
        Task<(PlatformAppealDto? appeal, string? error)> ReviewAsync(int staffUserId, string actorRole, long appealId, UpdatePlatformAppealDto dto);
    }

    public class PlatformAppealService : IPlatformAppealService
    {
        private readonly AppDbContext _context;
        private readonly IPlatformSanctionService _sanctions;
        private readonly IStaffAuditService _audit;
        private readonly INotificationRepository _notifications;
        private readonly INotificationSender _notificationSender;
        private readonly ILogger<PlatformAppealService> _logger;

        public PlatformAppealService(
            AppDbContext context,
            IPlatformSanctionService sanctions,
            IStaffAuditService audit,
            INotificationRepository notifications,
            INotificationSender notificationSender,
            ILogger<PlatformAppealService> logger)
        {
            _context = context;
            _sanctions = sanctions;
            _audit = audit;
            _notifications = notifications;
            _notificationSender = notificationSender;
            _logger = logger;
        }

        public async Task<(PlatformAppealDto? appeal, string? error)> CreateAsync(int userId, CreatePlatformAppealDto dto)
        {
            var message = (dto.Message ?? string.Empty).Trim();
            if (message.Length < 10)
                return (null, "Опишите причину апелляции (минимум 10 символов)");
            if (message.Length > 2000)
                return (null, "Текст слишком длинный");

            await _sanctions.ExpireOverdueAsync();

            var sanction = await _context.PlatformSanctions.FirstOrDefaultAsync(s => s.Id == dto.SanctionId);
            if (sanction == null)
                return (null, "Санкция не найдена");
            if (sanction.TargetUserId != userId)
                return (null, "Это не ваша санкция");
            if (sanction.Status != PlatformSanctionStatuses.Active)
                return (null, "Апелляцию можно подать только на активную санкцию");
            if (sanction.Type == PlatformSanctionTypes.Warning)
                return (null, "На предупреждение апелляция не нужна");

            var hasOpen = await _context.PlatformAppeals.AnyAsync(a =>
                a.SanctionId == sanction.Id &&
                AppealStatuses.OpenLike.Contains(a.Status));
            if (hasOpen)
                return (null, "По этой санкции уже есть открытая апелляция");

            var appeal = new PlatformAppeal
            {
                SanctionId = sanction.Id,
                UserId = userId,
                Message = message,
                Status = AppealStatuses.Open,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            _context.PlatformAppeals.Add(appeal);
            await _context.SaveChangesAsync();

            await _audit.WriteAsync(
                userId,
                StaffAuditActions.AppealCreated,
                targetUserId: userId,
                entityType: "PlatformAppeal",
                entityId: appeal.Id.ToString(),
                details: $"sanction #{sanction.Id} ({sanction.Type})");

            _logger.LogInformation("Appeal {AppealId} created by user {UserId} for sanction {SanctionId}",
                appeal.Id, userId, sanction.Id);

            return (await MapAsync(appeal.Id), null);
        }

        public async Task<List<PlatformAppealDto>> GetMineAsync(int userId)
        {
            var items = await _context.PlatformAppeals.AsNoTracking()
                .Where(a => a.UserId == userId)
                .OrderByDescending(a => a.CreatedAt)
                .Take(50)
                .Include(a => a.Sanction)
                .Include(a => a.User)
                .Include(a => a.ReviewedByUser)
                .ToListAsync();

            return items.Select(Map).ToList();
        }

        public async Task<(List<PlatformAppealDto>? appeals, string? error)> GetStaffAsync(
            int actorUserId,
            string actorRole,
            StaffQueueQuery filter)
        {
            if (!SupportTicketService.CanUseLeadFilters(actorRole, filter, ticketsQueue: false, out var filterError))
                return (null, filterError);

            var query = _context.PlatformAppeals.AsNoTracking().AsQueryable();
            if (!StaffQueueAccess.CanSeeOthersSafetyCases(actorRole))
                query = query.Where(a => a.ReviewedByUserId == null || a.ReviewedByUserId == actorUserId);

            if (filter.Status != "all")
            {
                if (filter.Status == AppealStatuses.Open)
                    query = query.Where(a => AppealStatuses.OpenLike.Contains(a.Status));
                else
                    query = query.Where(a => a.Status == filter.Status);
            }

            if (filter.FromUtc.HasValue)
                query = query.Where(a => a.CreatedAt >= filter.FromUtc.Value);
            if (filter.ToUtc.HasValue)
                query = query.Where(a => a.CreatedAt <= filter.ToUtc.Value);
            if (filter.AssigneeUserId.HasValue)
                query = query.Where(a => a.ReviewedByUserId == filter.AssigneeUserId.Value);
            if (filter.UserId.HasValue)
                query = query.Where(a => a.UserId == filter.UserId.Value);
            else if (!string.IsNullOrWhiteSpace(filter.User))
            {
                if (int.TryParse(filter.User, out var id) && id > 0)
                    query = query.Where(a => a.UserId == id);
                else
                {
                    var nick = filter.User.ToLower();
                    query = query.Where(a => a.User != null && a.User.Nickname.ToLower().Contains(nick));
                }
            }

            var items = await query
                .OrderByDescending(a => a.CreatedAt)
                .Take(filter.Take)
                .Include(a => a.Sanction)
                .Include(a => a.User)
                .Include(a => a.ReviewedByUser)
                .ToListAsync();

            return (items.Select(Map).ToList(), null);
        }

        public async Task<(PlatformAppealDto? appeal, string? error)> ReviewAsync(
            int staffUserId,
            string actorRole,
            long appealId,
            UpdatePlatformAppealDto dto)
        {
            var appeal = await _context.PlatformAppeals
                .Include(a => a.Sanction)
                .FirstOrDefaultAsync(a => a.Id == appealId);
            if (appeal == null)
                return (null, "Апелляция не найдена");
            if (!StaffQueueAccess.CanViewSafetyCase(actorRole, staffUserId, appeal.ReviewedByUserId))
                return (null, "Нет доступа");

            if (!AppealStatuses.OpenLike.Contains(appeal.Status) &&
                string.IsNullOrWhiteSpace(dto.Status))
            {
                return (null, "Апелляция уже закрыта");
            }

            var taking = string.Equals(dto.Status, AppealStatuses.InReview, StringComparison.OrdinalIgnoreCase);
            if (taking)
            {
                if (!StaffQueueAccess.IsFree(appeal.ReviewedByUserId)
                    && appeal.ReviewedByUserId != staffUserId
                    && !StaffQueueAccess.CanSeeOthersSafetyCases(actorRole))
                    return (null, "Апелляция уже в работе у другого сотрудника");
                appeal.ReviewedByUserId = staffUserId;
                appeal.Status = AppealStatuses.InReview;
            }
            else if ((!string.IsNullOrWhiteSpace(dto.Status) || !string.IsNullOrWhiteSpace(dto.StaffNote))
                     && !StaffQueueAccess.CanWorkSafetyCase(actorRole, staffUserId, appeal.ReviewedByUserId))
            {
                return (null, "Сначала возьмите апелляцию в работу");
            }

            if (!string.IsNullOrWhiteSpace(dto.StaffNote))
            {
                var note = dto.StaffNote.Trim();
                if (note.Length > 500)
                    return (null, "Заметка слишком длинная");
                appeal.StaffNote = note;
            }

            if (!string.IsNullOrWhiteSpace(dto.Status))
            {
                var status = dto.Status.Trim().ToLowerInvariant();
                if (!AppealStatuses.IsKnown(status))
                    return (null, "Неизвестный статус");

                if (status is AppealStatuses.Approved or AppealStatuses.Rejected)
                {
                    appeal.Status = status;
                    appeal.ResolvedAt = DateTime.UtcNow;
                    appeal.ReviewedByUserId = staffUserId;

                    if (status == AppealStatuses.Approved && dto.RevokeSanction &&
                        appeal.Sanction != null &&
                        appeal.Sanction.Status == PlatformSanctionStatuses.Active)
                    {
                        // No revoke-reason text: note (if any) already goes in the appeal notification.
                        var (_, revokeError) = await _sanctions.RevokeAsync(
                            staffUserId,
                            appeal.SanctionId,
                            reason: null);
                        if (revokeError != null)
                            return (null, revokeError);
                    }

                    await NotifyUserAsync(
                        appeal.UserId,
                        appeal.Id,
                        status == AppealStatuses.Approved
                            ? "Апелляция одобрена"
                            : "Апелляция отклонена",
                        appeal.StaffNote);
                }
                else if (!taking)
                {
                    appeal.Status = status;
                    appeal.ReviewedByUserId ??= staffUserId;
                }
            }

            appeal.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            await _audit.WriteAsync(
                staffUserId,
                StaffAuditActions.AppealReviewed,
                targetUserId: appeal.UserId,
                entityType: "PlatformAppeal",
                entityId: appeal.Id.ToString(),
                details: $"{appeal.Status}: {appeal.StaffNote}");

            return (await MapAsync(appealId), null);
        }

        private async Task NotifyUserAsync(int userId, long appealId, string title, string? note)
        {
            var trimmed = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            // Avoid "Апелляция отклонена: Апелляция отклонена" when note repeats the title.
            var message = trimmed == null ||
                          string.Equals(trimmed, title, StringComparison.OrdinalIgnoreCase)
                ? title
                : $"{title}. {trimmed}";

            var notification = new NotificationModel
            {
                UserId = userId,
                Type = NotificationType.PlatformAppeal,
                PayloadJson = JsonSerializer.Serialize(new
                {
                    AppealId = appealId,
                    Message = message,
                    Title = title
                }),
                CreatedAt = DateTime.UtcNow
            };
            await _notifications.CreateNotificationAsync(notification);
            await _notificationSender.SendToUserAsync(notification);
        }

        private async Task<PlatformAppealDto?> MapAsync(long id)
        {
            var a = await _context.PlatformAppeals.AsNoTracking()
                .Include(x => x.Sanction)
                .Include(x => x.User)
                .Include(x => x.ReviewedByUser)
                .FirstOrDefaultAsync(x => x.Id == id);
            return a == null ? null : Map(a);
        }

        private static PlatformAppealDto Map(PlatformAppeal a) => new()
        {
            Id = a.Id,
            SanctionId = a.SanctionId,
            SanctionType = a.Sanction?.Type ?? string.Empty,
            SanctionStatus = a.Sanction?.Status ?? string.Empty,
            SanctionReason = a.Sanction?.Reason ?? string.Empty,
            SanctionExpiresAt = a.Sanction?.ExpiresAt,
            UserId = a.UserId,
            UserNickname = a.User?.Nickname,
            Message = a.Message,
            Status = a.Status,
            StaffNote = a.StaffNote,
            ReviewedByUserId = a.ReviewedByUserId,
            ReviewedByNickname = a.ReviewedByUser?.Nickname,
            CreatedAt = a.CreatedAt,
            UpdatedAt = a.UpdatedAt,
            ResolvedAt = a.ResolvedAt
        };
    }
}
