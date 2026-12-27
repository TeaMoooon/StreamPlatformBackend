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
    [Route("api/staff/reports")]
    [Authorize(Policy = "StaffModerator")]
    public class StaffReportsController : ControllerBase
    {
        private readonly IPlatformReportService _reports;

        public StaffReportsController(IPlatformReportService reports)
        {
            _reports = reports;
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
                    ReportStatuses.IsListFilter, out var query, out var parseError))
                return BadRequest(new { message = parseError });

            var (items, error) = await _reports.ListAsync(GetCurrentUserId(), GetCurrentRole(), query);
            if (error != null)
                return BadRequest(new { message = error });
            return Ok(items);
        }

        [HttpGet("{id:long}")]
        public async Task<IActionResult> Get(long id)
        {
            var (report, error) = await _reports.GetByIdAsync(GetCurrentUserId(), GetCurrentRole(), id);
            if (error == "Нет доступа")
                return Forbid();
            if (report == null)
                return NotFound(new { message = error ?? "Жалоба не найдена" });
            return Ok(report);
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Update(long id, [FromBody] UpdatePlatformReportDto dto)
        {
            var actorId = GetCurrentUserId();
            var (report, error) = await _reports.UpdateAsync(actorId, GetCurrentRole(), id, dto);
            if (error == "Нет доступа")
                return Forbid();
            if (error != null)
                return BadRequest(new { message = error });

            return Ok(report);
        }

        private int GetCurrentUserId()
        {
            var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userIdClaim) || !int.TryParse(userIdClaim, out var id))
                throw new UnauthorizedAccessException("Неверный токен авторизации");
            return id;
        }

        private string GetCurrentRole() =>
            UserRole.Normalize(User.FindFirstValue(ClaimTypes.Role) ?? UserRole.User);
    }
}
