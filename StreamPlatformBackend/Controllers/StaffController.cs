using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreamPlatformBackend.Constants;
using StreamPlatformBackend.DTO.StaffDTO;
using StreamPlatformBackend.Models.Enums;
using StreamPlatformBackend.Services;
using System.Security.Claims;

namespace StreamPlatformBackend.Controllers
{
    [ApiController]
    [Route("api/staff")]
    [Authorize(Policy = "StaffOnly")]
    public class StaffController : ControllerBase
    {
        private readonly IStaffAuditService _staffAuditService;
        private readonly IStaffUserService _staffUsers;
        private readonly IStaffStatsService _staffStats;
        private readonly ISupportTicketService _tickets;
        private readonly ILogger<StaffController> _logger;

        public StaffController(
            IStaffAuditService staffAuditService,
            IStaffUserService staffUsers,
            IStaffStatsService staffStats,
            ISupportTicketService tickets,
            ILogger<StaffController> logger)
        {
            _staffAuditService = staffAuditService;
            _staffUsers = staffUsers;
            _staffStats = staffStats;
            _tickets = tickets;
            _logger = logger;
        }

        /// <summary>
        /// Who am I in staff context — used to verify roles/JWT wiring.
        /// </summary>
        [HttpGet("me")]
        public Task<IActionResult> Me()
        {
            var userId = GetCurrentUserId();
            var role = UserRole.Normalize(User.FindFirstValue(ClaimTypes.Role) ?? UserRole.User);
            var nickname = User.Identity?.Name ?? string.Empty;

            // Do not write audit on every /me poll — floods the log.

            return Task.FromResult<IActionResult>(Ok(new
            {
                userId,
                nickname,
                role,
                permissions = new
                {
                    canAccessStaffPanel = UserRole.CanAccessStaffPanel(role),
                    canManageTickets = UserRole.CanManageTickets(role),
                    canModeratePlatform = UserRole.CanModeratePlatform(role),
                    canManageStaffRoles = UserRole.CanManageStaffRoles(role),
                    canSeeOthersTickets = StaffQueueAccess.CanSeeOthersTickets(role),
                    canSeeOthersSafetyCases = StaffQueueAccess.CanSeeOthersSafetyCases(role)
                }
            }));
        }

        /// <summary>
        /// Recent platform staff audit entries (all staff).
        /// </summary>
        [HttpGet("audit")]
        public async Task<IActionResult> GetAudit(
            [FromQuery] int take = 40,
            [FromQuery] bool includeAccess = false,
            [FromQuery] long? beforeId = null)
        {
            var role = UserRole.Normalize(User.FindFirstValue(ClaimTypes.Role) ?? UserRole.User);
            var logs = await _staffAuditService.GetRecentAsync(take, includeAccess, beforeId);
            return Ok(logs.Select(l => new
            {
                l.Id,
                l.Action,
                l.EntityType,
                l.EntityId,
                Details = StaffAuditVisibility.DetailsFor(role, l.Action, l.Details),
                l.CreatedAt,
                ActorUserId = l.ActorUserId,
                ActorNickname = l.Actor?.Nickname,
                TargetUserId = l.TargetUserId,
                TargetNickname = l.TargetUser?.Nickname
            }));
        }

        /// <summary>
        /// Basic queue counters for the staff panel header.
        /// </summary>
        [HttpGet("stats")]
        public async Task<IActionResult> GetStats()
        {
            var stats = await _staffStats.GetQueueStatsAsync(TimeSpan.FromHours(24));
            var role = UserRole.Normalize(User.FindFirstValue(ClaimTypes.Role) ?? UserRole.User);
            if (!UserRole.CanModeratePlatform(role))
            {
                stats.ReportsNew = 0;
                stats.ReportsInProgress = 0;
                stats.AppealsOpen = 0;
                stats.ActiveSanctions = 0;
                stats.StaleReports = 0;
            }

            if (!UserRole.CanManageTickets(role))
            {
                stats.TicketsOpen = 0;
                stats.TicketsInProgress = 0;
                stats.TicketsWaitingUser = 0;
                stats.StaleTickets = 0;
            }

            return Ok(stats);
        }

        /// <summary>
        /// Search users by nickname, email, or id.
        /// </summary>
        [HttpGet("users")]
        public async Task<IActionResult> SearchUsers([FromQuery] string q = "", [FromQuery] int take = 20)
        {
            if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2)
                return BadRequest(new { message = "Введите минимум 2 символа для поиска" });

            var viewerRole = UserRole.Normalize(User.FindFirstValue(ClaimTypes.Role) ?? UserRole.User);
            if (!UserRole.CanModeratePlatform(viewerRole))
                return Forbid();

            var users = await _staffUsers.SearchAsync(q, take);
            return Ok(users);
        }

        [HttpGet("users/{id:int}")]
        public async Task<IActionResult> GetUser(int id, [FromQuery] long? ticketId = null)
        {
            var viewerRole = UserRole.Normalize(User.FindFirstValue(ClaimTypes.Role) ?? UserRole.User);
            var user = await _staffUsers.GetByIdAsync(id);
            if (user == null) return NotFound(new { message = "Пользователь не найден" });

            // Support keeps a masked email. Sanction reasons appear only for the author of a ticket they can open.
            if (!UserRole.CanModeratePlatform(viewerRole))
            {
                user.Email = MaskEmail(user.Email);
                var revealReasons = ticketId is > 0
                    && await _tickets.CanStaffSeeAuthorSanctionsAsync(GetCurrentUserId(), viewerRole, ticketId.Value, id);
                if (!revealReasons)
                    user.ActiveSanctions.Clear();
            }

            return Ok(user);
        }

        [HttpGet("users/{id:int}/history/sanctions")]
        public Task<IActionResult> SanctionHistory(int id, [FromQuery] int take = 10, [FromQuery] long? beforeId = null)
            => HistoryPage(id, UserRole.CanModeratePlatform, () => _staffUsers.ListSanctionHistoryAsync(id, take, beforeId));

        [HttpGet("colleagues")]
        public async Task<IActionResult> Colleagues([FromQuery] string? queue = null)
        {
            var role = UserRole.Normalize(User.FindFirstValue(ClaimTypes.Role) ?? UserRole.User);
            var ticketsQueue = string.Equals(queue, "tickets", StringComparison.OrdinalIgnoreCase);
            var safetyQueue = string.Equals(queue, "reports", StringComparison.OrdinalIgnoreCase)
                || string.Equals(queue, "appeals", StringComparison.OrdinalIgnoreCase);
            if (ticketsQueue && !StaffQueueAccess.CanSeeOthersTickets(role))
                return Forbid();
            if (safetyQueue && !StaffQueueAccess.CanSeeOthersSafetyCases(role))
                return Forbid();
            if (!ticketsQueue && !safetyQueue
                && !StaffQueueAccess.CanSeeOthersTickets(role)
                && !StaffQueueAccess.CanSeeOthersSafetyCases(role))
                return Forbid();

            var items = await _staffUsers.ListColleaguesAsync(role, queue);
            return Ok(items.Select(c => new
            {
                c.Id,
                c.Nickname,
                role = UserRole.Normalize(c.Role)
            }));
        }

        [HttpGet("users/{id:int}/history/tickets")]
        public Task<IActionResult> TicketHistory(int id, [FromQuery] int take = 10, [FromQuery] long? beforeId = null)
            => HistoryPage(id, UserRole.CanManageTickets, () =>
                _staffUsers.ListTicketHistoryAsync(id, take, beforeId, GetCurrentUserId(), UserRole.Normalize(User.FindFirstValue(ClaimTypes.Role))));

        [HttpGet("users/{id:int}/history/reports")]
        public Task<IActionResult> ReportHistory(int id, [FromQuery] int take = 10, [FromQuery] long? beforeId = null)
            => HistoryPage(id, UserRole.CanModeratePlatform, () =>
                _staffUsers.ListReportHistoryAsync(id, take, beforeId, GetCurrentUserId(), UserRole.Normalize(User.FindFirstValue(ClaimTypes.Role))));

        [HttpGet("users/{id:int}/history/logins")]
        public Task<IActionResult> LoginHistory(int id, [FromQuery] int take = 10, [FromQuery] long? beforeId = null)
            => HistoryPage(id, UserRole.CanModeratePlatform, () => _staffUsers.ListLoginHistoryAsync(id, take, beforeId));

        [HttpGet("users/{id:int}/history/security")]
        public Task<IActionResult> SecurityHistory(
            int id,
            [FromQuery] int take = 10,
            [FromQuery] long? beforeId = null,
            [FromQuery] string? action = null)
        {
            if (!UserSecurityActions.TryNormalize(action, out var normalized))
                return Task.FromResult<IActionResult>(BadRequest(new { message = "Неизвестный тип события" }));
            return HistoryPage(
                id,
                UserRole.CanModeratePlatform,
                () => _staffUsers.ListSecurityHistoryAsync(id, take, beforeId, normalized));
        }

        private async Task<IActionResult> HistoryPage<T>(int id, Func<string?, bool> allowed, Func<Task<List<T>?>> load)
        {
            var role = UserRole.Normalize(User.FindFirstValue(ClaimTypes.Role) ?? UserRole.User);
            if (!allowed(role))
                return Forbid();
            var page = await load();
            if (page == null) return NotFound(new { message = "Пользователь не найден" });
            return Ok(page);
        }

        /// <summary>
        /// Assign global role (Admin / Owner only; Owner required for Admin/Owner grants).
        /// </summary>
        [HttpPut("users/{id:int}/role")]
        [Authorize(Policy = "StaffAdmin")]
        public async Task<IActionResult> SetRole(int id, [FromBody] SetStaffRoleDto dto)
        {
            var actorId = GetCurrentUserId();
            var actorRole = User.FindFirstValue(ClaimTypes.Role) ?? UserRole.User;
            var (user, error) = await _staffUsers.SetRoleAsync(actorId, actorRole, id, dto.Role);
            if (error != null)
                return BadRequest(new { message = error });

            return Ok(user);
        }

        private int GetCurrentUserId()
        {
            var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userIdClaim) || !int.TryParse(userIdClaim, out var id))
                throw new UnauthorizedAccessException("Неверный токен авторизации");
            return id;
        }

        /// <summary>a***@domain.com — enough for Support matching, not full PII dump.</summary>
        private static string? MaskEmail(string? email)
        {
            if (string.IsNullOrWhiteSpace(email))
                return email;

            var at = email.IndexOf('@');
            if (at <= 0 || at == email.Length - 1)
                return "***";

            var local = email[..at];
            var domain = email[(at + 1)..];
            var visible = local.Length == 1 ? "*" : local[0] + "***";
            return $"{visible}@{domain}";
        }
    }
}
