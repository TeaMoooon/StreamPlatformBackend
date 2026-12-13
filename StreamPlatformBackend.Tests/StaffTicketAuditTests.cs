using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StreamPlatformBackend.Constants;
using StreamPlatformBackend.Controllers;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.DTO.StaffDTO;
using StreamPlatformBackend.Models;
using StreamPlatformBackend.Models.Enums;
using StreamPlatformBackend.Models.Staff;
using StreamPlatformBackend.Models.User;
using StreamPlatformBackend.Services;
using StreamPlatformBackend.Services.NotificationService;

namespace StreamPlatformBackend.Tests
{
    public class StaffTicketAuditTests
    {
        [Fact]
        public async Task Reply_OnOpenTicket_RecordsReplyAndStatusChange()
        {
            await using var db = NewDb();
            SeedPeople(db);
            db.SupportTickets.Add(Ticket(3, TicketStatuses.Open));
            await db.SaveChangesAsync();
            var service = NewService(db, out var audit);

            var (ticket, error) = await service.AddStaffMessageAsync(8, 3, "Посмотрели");

            Assert.Null(error);
            Assert.Equal(TicketStatuses.InProgress, ticket!.Status);
            var rows = await audit.GetRecentAsync(10);
            Assert.Equal(2, rows.Count);
            Assert.Equal(StaffAuditActions.TicketStatusChanged, rows[0].Action);
            Assert.Equal("открыт → в работе", rows[0].Details);
            Assert.Equal(StaffAuditActions.TicketReplied, rows[1].Action);
            Assert.Equal(4, rows[1].TargetUserId);
            Assert.DoesNotContain(rows, r => r.Action == StaffAuditActions.TicketAssigned);
        }

        [Fact]
        public async Task Reply_WhenAlreadyInProgress_DoesNotRecordStatus()
        {
            await using var db = NewDb();
            SeedPeople(db);
            db.SupportTickets.Add(Ticket(3, TicketStatuses.InProgress, assignee: 8));
            await db.SaveChangesAsync();
            var service = NewService(db, out var audit);

            var (_, error) = await service.AddStaffMessageAsync(8, 3, "Ещё раз");

            Assert.Null(error);
            var rows = await audit.GetRecentAsync(10);
            Assert.Single(rows);
            Assert.Equal(StaffAuditActions.TicketReplied, rows[0].Action);
        }

        [Fact]
        public async Task Update_AssignTakeoverAndResolve_RecordsBoth()
        {
            await using var db = NewDb();
            SeedPeople(db);
            db.SupportTickets.Add(Ticket(3, TicketStatuses.InProgress, assignee: 9));
            await db.SaveChangesAsync();
            var service = NewService(db, out var audit);

            var (ticket, error) = await service.UpdateStaffAsync(8, 3, new UpdateSupportTicketDto
            {
                AssignToMe = true,
                Status = TicketStatuses.Resolved
            });

            Assert.Null(error);
            Assert.Equal(8, ticket!.AssigneeUserId);
            var rows = await audit.GetRecentAsync(10);
            Assert.Equal(2, rows.Count);
            Assert.Equal(StaffAuditActions.TicketStatusChanged, rows[0].Action);
            Assert.Equal("в работе → решён", rows[0].Details);
            Assert.Equal(StaffAuditActions.TicketAssigned, rows[1].Action);
            Assert.Equal("Был исполнитель #9", rows[1].Details);
        }

        [Fact]
        public async Task Update_AssignWhenAlreadyMine_WritesNothing()
        {
            await using var db = NewDb();
            SeedPeople(db);
            db.SupportTickets.Add(Ticket(3, TicketStatuses.InProgress, assignee: 8));
            await db.SaveChangesAsync();
            var service = NewService(db, out var audit);

            var (_, error) = await service.UpdateStaffAsync(8, 3, new UpdateSupportTicketDto { AssignToMe = true });

            Assert.Null(error);
            Assert.Empty(await audit.GetRecentAsync(10));
        }

        [Fact]
        public async Task Update_Escalate_RecordsReportId_Once()
        {
            await using var db = NewDb();
            SeedPeople(db);
            db.SupportTickets.Add(Ticket(3, TicketStatuses.Open));
            await db.SaveChangesAsync();
            var reports = new Mock<IPlatformReportService>();
            reports.Setup(r => r.CreateAsync(8, It.IsAny<CreatePlatformReportDto>()))
                .ReturnsAsync((new PlatformReportDto { Id = 55 }, (string?)null));
            var service = NewService(db, out var audit, reports.Object);

            var dto = new UpdateSupportTicketDto
            {
                EscalateToReport = true,
                EscalateReason = "spam",
                EscalateDetails = "повтор",
                EscalateTargetUserId = 9
            };
            var (first, firstError) = await service.UpdateStaffAsync(8, 3, dto);
            var (_, secondError) = await service.UpdateStaffAsync(8, 3, dto);

            Assert.Null(firstError);
            Assert.Null(secondError);
            Assert.Equal(55, first!.EscalatedReportId);
            var rows = await audit.GetRecentAsync(10);
            Assert.Single(rows);
            Assert.Equal(StaffAuditActions.TicketEscalated, rows[0].Action);
            Assert.Equal("Жалоба #55", rows[0].Details);
            Assert.Equal("3", rows[0].EntityId);
        }

        [Fact]
        public async Task Download_ExistingFile_RecordsOpener()
        {
            var path = Path.GetTempFileName();
            try
            {
                var attachments = new Mock<ITicketAttachmentService>();
                attachments.Setup(a => a.OpenForStaffAsync(3, 9)).ReturnsAsync((
                    new SupportTicketAttachment
                    {
                        Id = 9,
                        TicketId = 3,
                        FileName = "shot.png",
                        ContentType = "image/png",
                        StoredPath = "tickets/3/x.png",
                        Ticket = new SupportTicket { Id = 3, UserId = 4, Subject = "s" }
                    },
                    (string?)null));
                attachments.Setup(a => a.FullPath("tickets/3/x.png")).Returns(path);
                var audit = new Mock<IStaffAuditService>();
                var controller = new StaffTicketsController(
                    Mock.Of<ISupportTicketService>(),
                    Mock.Of<ISettingsService>(),
                    audit.Object,
                    attachments.Object);
                controller.ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                        {
                            new Claim(ClaimTypes.NameIdentifier, "7")
                        }, "test"))
                    }
                };

                var result = await controller.Download(3, 9);

                Assert.IsType<PhysicalFileResult>(result);
                audit.Verify(a => a.WriteAsync(
                    7,
                    StaffAuditActions.TicketFileOpened,
                    4,
                    "SupportTicket",
                    "3",
                    "Файл #9"), Times.Once);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task Download_MissingFile_DoesNotRecord()
        {
            var attachments = new Mock<ITicketAttachmentService>();
            attachments.Setup(a => a.OpenForStaffAsync(3, 9)).ReturnsAsync((
                new SupportTicketAttachment
                {
                    Id = 9,
                    TicketId = 3,
                    FileName = "shot.png",
                    ContentType = "image/png",
                    StoredPath = "missing.png",
                    Ticket = new SupportTicket { Id = 3, UserId = 4, Subject = "s" }
                },
                (string?)null));
            attachments.Setup(a => a.FullPath("missing.png")).Returns(Path.Combine(Path.GetTempPath(), "staff-audit-missing-file"));
            var audit = new Mock<IStaffAuditService>();
            var controller = new StaffTicketsController(
                Mock.Of<ISupportTicketService>(),
                Mock.Of<ISettingsService>(),
                audit.Object,
                attachments.Object);
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, "7")
                    }, "test"))
                }
            };

            var result = await controller.Download(3, 9);

            Assert.IsType<NotFoundObjectResult>(result);
            audit.Verify(a => a.WriteAsync(
                It.IsAny<int>(),
                It.IsAny<string>(),
                It.IsAny<int?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>()), Times.Never);
        }

        private static AppDbContext NewDb()
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"db_{Guid.NewGuid():N}")
                .ConfigureWarnings(w => w.Ignore(
                    Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .Options;
            return new AppDbContext(options);
        }

        private static void SeedPeople(AppDbContext db)
        {
            db.Users.AddRange(
                Person(4, "author"),
                Person(8, "staff"),
                Person(9, "other"));
        }

        private static UserModel Person(int id, string nick) => new()
        {
            Id = id,
            Email = $"{nick}@test.local",
            Nickname = nick,
            Role = UserRole.Support,
            PasswordHash = "x",
            StreamKey = $"live_{id}_x"
        };

        private static SupportTicket Ticket(long id, string status, int? assignee = null) => new()
        {
            Id = id,
            UserId = 4,
            Category = TicketCategories.Other,
            Subject = "Ключ",
            Status = status,
            AssigneeUserId = assignee
        };

        private static SupportTicketService NewService(
            AppDbContext db,
            out StaffAuditService audit,
            IPlatformReportService? reports = null)
        {
            audit = new StaffAuditService(db, NullLogger<StaffAuditService>.Instance);
            var notes = new Mock<INotificationRepository>();
            notes.Setup(n => n.CreateNotificationAsync(It.IsAny<NotificationModel>()))
                .ReturnsAsync((NotificationModel n) => n);
            var sender = new Mock<INotificationSender>();
            sender.Setup(s => s.SendToUserAsync(It.IsAny<NotificationModel>())).Returns(Task.CompletedTask);
            return new SupportTicketService(
                db,
                reports ?? Mock.Of<IPlatformReportService>(),
                audit,
                notes.Object,
                sender.Object,
                NullLogger<SupportTicketService>.Instance);
        }
    }
}
