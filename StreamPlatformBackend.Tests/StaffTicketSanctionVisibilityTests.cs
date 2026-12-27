using StreamPlatformBackend.Models.Enums;
using StreamPlatformBackend.Services;

namespace StreamPlatformBackend.Tests
{
    public class StaffTicketSanctionVisibilityTests
    {
        [Theory]
        [InlineData(UserRole.Support)]
        [InlineData(UserRole.SupportLead)]
        public void Support_WithoutTicket_DoesNotSeeReasons(string role)
        {
            Assert.False(StaffTicketSanctionVisibility.CanSeeAuthorReasons(
                role, viewerUserId: 10, requestedUserId: 4, ticketId: null,
                ticketAuthorId: 4, ticketAssigneeUserId: null, ticketExists: false));
        }

        [Theory]
        [InlineData(UserRole.Support)]
        [InlineData(UserRole.SupportLead)]
        public void Support_OnAuthorTicket_SeesReasons(string role)
        {
            Assert.True(StaffTicketSanctionVisibility.CanSeeAuthorReasons(
                role, viewerUserId: 10, requestedUserId: 4, ticketId: 7,
                ticketAuthorId: 4, ticketAssigneeUserId: null, ticketExists: true));
        }

        [Fact]
        public void Support_OnSomeoneElsesTicket_DoesNotSeeReasons()
        {
            Assert.False(StaffTicketSanctionVisibility.CanSeeAuthorReasons(
                UserRole.Support, viewerUserId: 10, requestedUserId: 4, ticketId: 7,
                ticketAuthorId: 5, ticketAssigneeUserId: null, ticketExists: true));
        }

        [Fact]
        public void LineSupport_OnColleagueTicket_DoesNotSeeReasons()
        {
            Assert.False(StaffTicketSanctionVisibility.CanSeeAuthorReasons(
                UserRole.Support, viewerUserId: 10, requestedUserId: 4, ticketId: 7,
                ticketAuthorId: 4, ticketAssigneeUserId: 11, ticketExists: true));
        }

        [Fact]
        public void SupportLead_OnColleagueTicket_SeesReasons()
        {
            Assert.True(StaffTicketSanctionVisibility.CanSeeAuthorReasons(
                UserRole.SupportLead, viewerUserId: 10, requestedUserId: 4, ticketId: 7,
                ticketAuthorId: 4, ticketAssigneeUserId: 11, ticketExists: true));
        }

        [Theory]
        [InlineData(UserRole.Safety)]
        [InlineData(UserRole.Admin)]
        [InlineData(UserRole.Owner)]
        public void SafetyAndAbove_SeeReasonsWithoutTicket(string role)
        {
            Assert.True(StaffTicketSanctionVisibility.CanSeeAuthorReasons(
                role, viewerUserId: 10, requestedUserId: 4, ticketId: null,
                ticketAuthorId: null, ticketAssigneeUserId: null, ticketExists: false));
        }
    }
}
