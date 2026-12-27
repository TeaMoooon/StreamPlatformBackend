using StreamPlatformBackend.Constants;
using StreamPlatformBackend.Models.Enums;
using StreamPlatformBackend.Services;

namespace StreamPlatformBackend.Tests
{
    public class StaffAuditVisibilityTests
    {
        [Theory]
        [InlineData(UserRole.Support)]
        [InlineData(UserRole.SupportLead)]
        public void Support_DoesNotSeeSanctionReasons(string role)
        {
            Assert.Null(StaffAuditVisibility.DetailsFor(role, StaffAuditActions.SanctionIssued, "chat_mute: spam"));
            Assert.Null(StaffAuditVisibility.DetailsFor(role, StaffAuditActions.SanctionRevoked, "ошибка"));
            Assert.Equal("ticket note", StaffAuditVisibility.DetailsFor(role, StaffAuditActions.TicketReplied, "ticket note"));
        }

        [Theory]
        [InlineData(UserRole.Safety)]
        [InlineData(UserRole.SafetyLead)]
        [InlineData(UserRole.Admin)]
        [InlineData(UserRole.Owner)]
        public void SafetyAndAbove_SeeSanctionReasons(string role)
        {
            Assert.Equal("chat_mute: spam", StaffAuditVisibility.DetailsFor(role, StaffAuditActions.SanctionIssued, "chat_mute: spam"));
            Assert.Equal("ошибка", StaffAuditVisibility.DetailsFor(role, StaffAuditActions.SanctionRevoked, "ошибка"));
        }
    }
}
