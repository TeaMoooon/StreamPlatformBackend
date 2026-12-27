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
    [Route("api/staff/appeals")]
    [Authorize(Policy = "StaffModerator")]
    public class StaffAppealsController : ControllerBase
    {
        private readonly IPlatformAppealService _appeals;

        public StaffAppealsController(IPlatformAppealService appeals)
        {
            _appeals = appeals;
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
                    AppealStatuses.IsKnown, out var query, out var parseError))
                return BadRequest(new { message = parseError });

            var (items, error) = await _appeals.GetStaffAsync(GetCurrentUserId(), GetCurrentRole(), query);
            if (error != null)
                return BadRequest(new { message = error });
            return Ok(items);
        }

        [HttpPut("{id:long}")]
        public async Task<IActionResult> Review(long id, [FromBody] UpdatePlatformAppealDto dto)
        {
            var staffId = GetCurrentUserId();
            var (appeal, error) = await _appeals.ReviewAsync(staffId, GetCurrentRole(), id, dto);
            if (error == "Нет доступа")
                return Forbid();
            if (error != null)
                return BadRequest(new { message = error });
            return Ok(appeal);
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
