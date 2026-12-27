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
    [Route("api/staff/tickets")]
    [Authorize(Policy = "StaffTickets")]
    public class StaffTicketsController : ControllerBase
    {
        private readonly ISupportTicketService _tickets;
        private readonly ISettingsService _settings;
        private readonly IStaffAuditService _audit;
        private readonly ITicketAttachmentService _attachments;

        public StaffTicketsController(
            ISupportTicketService tickets,
            ISettingsService settings,
            IStaffAuditService audit,
            ITicketAttachmentService attachments)
        {
            _tickets = tickets;
            _settings = settings;
            _audit = audit;
            _attachments = attachments;
        }

        [HttpGet]
        public async Task<IActionResult> List(
            [FromQuery] string? status = "open",
            [FromQuery] int take = 50,
            [FromQuery] DateTime? from = null,
            [FromQuery] DateTime? to = null,
            [FromQuery] int? assigneeUserId = null,
            [FromQuery] int? userId = null,
            [FromQuery] string? user = null)
        {
            if (!StaffQueueQuery.TryCreate(
                    status, take, from, to, assigneeUserId, userId, user,
                    TicketStatuses.IsKnown, out var query, out var parseError))
                return BadRequest(new { message = parseError });

            var (items, error) = await _tickets.ListForStaffAsync(GetCurrentUserId(), GetCurrentRole(), query);
            if (error != null)
                return BadRequest(new { message = error });
            return Ok(items);
        }

        [HttpGet("{id:long}")]
        public async Task<IActionResult> Get(long id)
        {
            var (ticket, error) = await _tickets.GetForStaffAsync(GetCurrentUserId(), GetCurrentRole(), id);
            if (error == "Нет доступа")
                return Forbid();
            if (error != null)
                return NotFound(new { message = error });
            return Ok(ticket);
        }

        [HttpGet("{id:long}/attachments/{attachmentId:long}")]
        public async Task<IActionResult> Download(long id, long attachmentId)
        {
            if (!await _tickets.CanStaffAccessAsync(GetCurrentUserId(), GetCurrentRole(), id))
                return NotFound(new { message = "Файл не найден" });

            var (file, error) = await _attachments.OpenForStaffAsync(id, attachmentId);
            if (file == null) return NotFound(new { message = error ?? "Файл не найден" });
            var path = _attachments.FullPath(file.StoredPath);
            if (!System.IO.File.Exists(path)) return NotFound(new { message = "Файл не найден" });
            await _audit.WriteAsync(
                GetCurrentUserId(),
                StaffAuditActions.TicketFileOpened,
                targetUserId: file.Ticket?.UserId,
                entityType: "SupportTicket",
                entityId: id.ToString(),
                details: $"Файл #{file.Id}");
            Response.Headers.ContentDisposition = $"inline; filename=\"{file.FileName}\"";
            return PhysicalFile(path, file.ContentType);
        }

        [HttpPost("{id:long}/messages")]
        public async Task<IActionResult> AddMessage(long id, [FromBody] AddSupportTicketMessageDto dto)
        {
            var (ticket, error) = await _tickets.AddStaffMessageAsync(GetCurrentUserId(), GetCurrentRole(), id, dto.Message);
            if (error == "Нет доступа")
                return Forbid();
            if (error != null)
                return BadRequest(new { message = error });
            return Ok(ticket);
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] UpdateSupportTicketDto dto)
        {
            var (ticket, error) = await _tickets.UpdateStaffAsync(GetCurrentUserId(), GetCurrentRole(), id, dto);
            if (error == "Нет доступа")
                return Forbid();
            if (error != null)
                return BadRequest(new { message = error });
            return Ok(ticket);
        }

        /// <summary>
        /// Reset stream key for the ticket owner (Support+). Does not reveal the new key to staff.
        /// </summary>
        [HttpPost("{id:long}/reset-stream-key")]
        public async Task<IActionResult> ResetStreamKey(long id)
        {
            var actorId = GetCurrentUserId();
            var role = GetCurrentRole();
            var (ticket, error) = await _tickets.GetForStaffAsync(actorId, role, id);
            if (error == "Нет доступа")
                return Forbid();
            if (error != null || ticket == null)
                return NotFound(new { message = error ?? "Тикет не найден" });

            try
            {
                await _settings.RegenerateStreamKeyAsync(ticket.UserId);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { message = ex.Message });
            }

            await _audit.WriteAsync(
                actorId,
                StaffAuditActions.StreamKeyReset,
                targetUserId: ticket.UserId,
                entityType: "SupportTicket",
                entityId: ticket.Id.ToString(),
                details: "Stream key regenerated via support ticket");

            await _tickets.AddStaffMessageAsync(
                actorId,
                role,
                id,
                "Ключ трансляции был сброшен. Новый ключ доступен владельцу канала в панели стрима.",
                requireTaken: false);

            var (updated, _) = await _tickets.GetForStaffAsync(actorId, role, id);
            return Ok(new { message = "Ключ сброшен", ticket = updated });
        }

        private int GetCurrentUserId()
        {
            var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userIdClaim) || !int.TryParse(userIdClaim, out var userId))
                throw new UnauthorizedAccessException("Неверный токен авторизации");
            return userId;
        }

        private string GetCurrentRole() =>
            UserRole.Normalize(User.FindFirstValue(ClaimTypes.Role) ?? UserRole.User);
    }
}
