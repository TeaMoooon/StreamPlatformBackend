using Azure;
using Microsoft.EntityFrameworkCore;
using StreamPlatformBackend.Models;
using StreamPlatformBackend.Models.Staff;
using StreamPlatformBackend.Models.Stream;
using StreamPlatformBackend.Models.User;

namespace StreamPlatformBackend.Data
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
        {
        }

        public DbSet<UserModel> Users { get; set; }
        public DbSet<RefreshToken> RefreshTokens { get; set; }
        public DbSet<UserLoginHistory> UserLoginHistories { get; set; }
        public DbSet<UserSecurityEvent> UserSecurityEvents { get; set; }
        public DbSet<UserNicknameHistory> UserNicknameHistories { get; set; }
        public DbSet<SubscriptionModel> Subscriptions { get; set; }
        public DbSet<StreamModel> Streams { get; set; }
        public DbSet<StreamCategoryModel> StreamCategories { get; set; }
        public DbSet<NotificationModel> Notifications { get; set; }
        public DbSet<UserSocialLink> UserSocialLinks { get; set; }
        public DbSet<StreamModerator> StreamModerators { get; set; }
        public DbSet<StreamChatBan> StreamChatBans { get; set; }
        public DbSet<StreamChatMessage> StreamChatMessages { get; set; }
        public DbSet<StreamChatModerationLog> StreamChatModerationLogs { get; set; }
        public DbSet<StaffAuditLog> StaffAuditLogs { get; set; }
        public DbSet<PlatformSanction> PlatformSanctions { get; set; }
        public DbSet<PlatformReport> PlatformReports { get; set; }
        public DbSet<PlatformReportReporter> PlatformReportReporters { get; set; }
        public DbSet<SupportTicket> SupportTickets { get; set; }
        public DbSet<SupportTicketAttachment> SupportTicketAttachments { get; set; }
        public DbSet<SupportTicketMessage> SupportTicketMessages { get; set; }
        public DbSet<PlatformAppeal> PlatformAppeals { get; set; }
        public DbSet<TagModel> Tags { get; set; }
        public DbSet<StreamTagModel> StreamTags { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Составной ключ для подписок (нельзя дважды подписаться на одного и того же)
            modelBuilder.Entity<SubscriptionModel>().HasKey(s => new { s.SubscriberId, s.TargetUserId });

            modelBuilder.Entity<SubscriptionModel>()
                .ToTable(t => t.HasCheckConstraint("CK_Subscription_NotSelf", "\"SubscriberId\" != \"TargetUserId\""));

            modelBuilder.Entity<SubscriptionModel>()
                .Property(s => s.IsActive)
                .HasDefaultValue(true);

            modelBuilder.Entity<SubscriptionModel>()
                .HasOne(s => s.Subscriber)
                .WithMany(u => u.Subscriptions)
                .HasForeignKey(s => s.SubscriberId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SubscriptionModel>()
                .HasOne(s => s.TargetUser)
                .WithMany(u => u.Subscribers)
                .HasForeignKey(s => s.TargetUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<StreamModel>()
                .HasOne(s => s.Category)
                .WithMany(c => c.Streams)
                .HasForeignKey(s => s.CategoryId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<NotificationModel>()
                .HasIndex(n => new { n.UserId, n.CreatedAt });

            modelBuilder.Entity<UserSocialLink>()
                .HasOne(s => s.User)
                .WithMany(u => u.SocialLinks)
                .HasForeignKey(s => s.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<RefreshToken>()
                .HasIndex(t => t.TokenHash)
                .IsUnique();

            modelBuilder.Entity<RefreshToken>()
                .HasIndex(t => new { t.UserId, t.RevokedAt });

            modelBuilder.Entity<RefreshToken>()
                .HasOne(t => t.User)
                .WithMany()
                .HasForeignKey(t => t.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<UserLoginHistory>()
                .HasOne(h => h.User)
                .WithMany()
                .HasForeignKey(h => h.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<UserLoginHistory>()
                .HasIndex(h => new { h.UserId, h.LoggedInAt });

            modelBuilder.Entity<UserSecurityEvent>()
                .HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<UserSecurityEvent>()
                .HasIndex(e => new { e.UserId, e.CreatedAt });

            modelBuilder.Entity<UserSecurityEvent>()
                .HasIndex(e => e.CreatedAt);

            modelBuilder.Entity<UserNicknameHistory>()
                .HasOne(h => h.User)
                .WithMany()
                .HasForeignKey(h => h.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<UserNicknameHistory>()
                .HasIndex(h => new { h.UserId, h.SetAt });

            // Lookup: кто владел ником в момент нарушения.
            modelBuilder.Entity<UserNicknameHistory>()
                .HasIndex(h => new { h.Nickname, h.SetAt });

            // История стримов: User -> StreamsHistory (1:N)
            modelBuilder.Entity<StreamModel>()
                .HasOne(s => s.User)
                .WithMany(u => u.StreamsHistory)
                .HasForeignKey(s => s.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            // Текущий стрим: User -> CurrentStream (1:1), через CurrentStreamId
            modelBuilder.Entity<UserModel>()
                .HasOne(u => u.CurrentStream)
                .WithMany() // нет обратной навигации
                .HasForeignKey(u => u.CurrentStreamId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<StreamModerator>()
                .HasOne(sm => sm.Streamer)
                .WithMany(u => u.Moderators)
                .HasForeignKey(sm => sm.StreamerId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<StreamModerator>()
                .HasOne(sm => sm.Moderator)
                .WithMany(u => u.ModeratedStreams)
                .HasForeignKey(sm => sm.ModeratorId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<StreamModerator>()
                .HasIndex(sm => new { sm.StreamerId, sm.ModeratorId })
                .IsUnique();

            modelBuilder.Entity<StreamChatBan>()
                .HasIndex(b => new { b.StreamerId, b.BannedUserId })
                .IsUnique();

            modelBuilder.Entity<StreamChatBan>()
                .HasOne(b => b.Streamer)
                .WithMany()
                .HasForeignKey(b => b.StreamerId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<StreamChatBan>()
                .HasOne(b => b.BannedUser)
                .WithMany()
                .HasForeignKey(b => b.BannedUserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<StreamChatBan>()
                .HasOne(b => b.BannedByUser)
                .WithMany()
                .HasForeignKey(b => b.BannedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<StreamChatMessage>()
                .HasOne(m => m.Stream)
                .WithMany()
                .HasForeignKey(m => m.StreamId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<StreamChatMessage>()
                .HasOne(m => m.Streamer)
                .WithMany()
                .HasForeignKey(m => m.StreamerId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<StreamChatMessage>()
                .HasOne(m => m.User)
                .WithMany()
                .HasForeignKey(m => m.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<StreamChatMessage>()
                .HasOne(m => m.DeletedByUser)
                .WithMany()
                .HasForeignKey(m => m.DeletedByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<StreamChatMessage>()
                .HasIndex(m => new { m.StreamId, m.CreatedAt });

            modelBuilder.Entity<StreamChatMessage>()
                .HasIndex(m => new { m.StreamerId, m.CreatedAt });

            modelBuilder.Entity<StreamChatMessage>()
                .HasIndex(m => new { m.UserId, m.CreatedAt });

            modelBuilder.Entity<StreamChatModerationLog>()
                .HasOne(l => l.Streamer)
                .WithMany()
                .HasForeignKey(l => l.StreamerId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<StreamChatModerationLog>()
                .HasOne(l => l.Actor)
                .WithMany()
                .HasForeignKey(l => l.ActorUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<StreamChatModerationLog>()
                .HasIndex(l => new { l.StreamerId, l.CreatedAt });

            modelBuilder.Entity<StaffAuditLog>()
                .HasOne(l => l.Actor)
                .WithMany()
                .HasForeignKey(l => l.ActorUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<StaffAuditLog>()
                .HasOne(l => l.TargetUser)
                .WithMany()
                .HasForeignKey(l => l.TargetUserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<StaffAuditLog>()
                .HasIndex(l => l.CreatedAt);

            modelBuilder.Entity<StaffAuditLog>()
                .HasIndex(l => new { l.ActorUserId, l.CreatedAt });

            modelBuilder.Entity<PlatformSanction>()
                .HasOne(s => s.TargetUser)
                .WithMany()
                .HasForeignKey(s => s.TargetUserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PlatformSanction>()
                .HasOne(s => s.IssuedByUser)
                .WithMany()
                .HasForeignKey(s => s.IssuedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<PlatformSanction>()
                .HasOne(s => s.RevokedByUser)
                .WithMany()
                .HasForeignKey(s => s.RevokedByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<PlatformSanction>()
                .HasIndex(s => new { s.TargetUserId, s.Status });

            modelBuilder.Entity<PlatformSanction>()
                .HasIndex(s => s.CreatedAt);

            modelBuilder.Entity<PlatformReport>()
                .HasOne(r => r.Reporter)
                .WithMany()
                .HasForeignKey(r => r.ReporterUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<PlatformReport>()
                .HasOne(r => r.TargetUser)
                .WithMany()
                .HasForeignKey(r => r.TargetUserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<PlatformReport>()
                .HasOne(r => r.Streamer)
                .WithMany()
                .HasForeignKey(r => r.StreamerId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<PlatformReport>()
                .HasOne(r => r.Assignee)
                .WithMany()
                .HasForeignKey(r => r.AssigneeUserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<PlatformReport>()
                .HasOne(r => r.LinkedSanction)
                .WithMany()
                .HasForeignKey(r => r.LinkedSanctionId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<SupportTicketAttachment>()
                .HasOne(a => a.Ticket)
                .WithMany(t => t.Attachments)
                .HasForeignKey(a => a.TicketId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PlatformReport>()
                .HasOne(r => r.Stream)
                .WithMany()
                .HasForeignKey(r => r.StreamId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<PlatformReport>()
                .HasIndex(r => new { r.Status, r.CreatedAt });

            modelBuilder.Entity<PlatformReport>()
                .HasIndex(r => new { r.ReporterUserId, r.CreatedAt });

            modelBuilder.Entity<PlatformReport>()
                .HasIndex(r => new { r.TargetUserId, r.CreatedAt });

            modelBuilder.Entity<PlatformReport>()
                .HasIndex(r => new { r.Status, r.TargetType, r.Reason, r.TargetUserId, r.StreamId, r.MessageId });

            modelBuilder.Entity<PlatformReportReporter>()
                .HasOne(x => x.Report)
                .WithMany(r => r.Reporters)
                .HasForeignKey(x => x.ReportId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PlatformReportReporter>()
                .HasOne(x => x.Reporter)
                .WithMany()
                .HasForeignKey(x => x.ReporterUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<PlatformReportReporter>()
                .HasIndex(x => new { x.ReportId, x.ReporterUserId })
                .IsUnique();

            modelBuilder.Entity<PlatformReportReporter>()
                .HasIndex(x => new { x.ReporterUserId, x.CreatedAt });

            modelBuilder.Entity<SupportTicket>()
                .HasOne(t => t.User)
                .WithMany()
                .HasForeignKey(t => t.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SupportTicket>()
                .HasOne(t => t.Assignee)
                .WithMany()
                .HasForeignKey(t => t.AssigneeUserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<SupportTicket>()
                .HasOne(t => t.EscalatedReport)
                .WithMany()
                .HasForeignKey(t => t.EscalatedReportId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<SupportTicket>()
                .HasIndex(t => new { t.Status, t.UpdatedAt });

            modelBuilder.Entity<SupportTicket>()
                .HasIndex(t => new { t.UserId, t.CreatedAt });

            modelBuilder.Entity<SupportTicketMessage>()
                .HasOne(m => m.Ticket)
                .WithMany(t => t.Messages)
                .HasForeignKey(m => m.TicketId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SupportTicketMessage>()
                .HasOne(m => m.Author)
                .WithMany()
                .HasForeignKey(m => m.AuthorUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SupportTicketMessage>()
                .HasIndex(m => new { m.TicketId, m.CreatedAt });

            modelBuilder.Entity<PlatformAppeal>()
                .HasOne(a => a.Sanction)
                .WithMany()
                .HasForeignKey(a => a.SanctionId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PlatformAppeal>()
                .HasOne(a => a.User)
                .WithMany()
                .HasForeignKey(a => a.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PlatformAppeal>()
                .HasOne(a => a.ReviewedByUser)
                .WithMany()
                .HasForeignKey(a => a.ReviewedByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<PlatformAppeal>()
                .HasIndex(a => new { a.Status, a.CreatedAt });

            modelBuilder.Entity<PlatformAppeal>()
                .HasIndex(a => new { a.UserId, a.CreatedAt });

            modelBuilder.Entity<PlatformAppeal>()
                .HasIndex(a => a.SanctionId);

            modelBuilder.Entity<StreamTagModel>()
                .HasKey(st => new { st.StreamId, st.TagId });

            modelBuilder.Entity<StreamTagModel>()
                .HasOne(st => st.Stream)
                .WithMany(s => s.Tags)
                .HasForeignKey(st => st.StreamId);

            modelBuilder.Entity<StreamTagModel>()
                .HasOne(st => st.Tag)
                .WithMany(t => t.Streams)
                .HasForeignKey(st => st.TagId);

            modelBuilder.Entity<TagModel>()
                .HasIndex(t => t.Slug)
                .IsUnique();

            
            modelBuilder.Entity<StreamModel>()
                .HasIndex(x => x.PublicId)
                .IsUnique();
        }

    }
}