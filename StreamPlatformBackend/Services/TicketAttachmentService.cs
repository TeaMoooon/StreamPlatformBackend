using Microsoft.EntityFrameworkCore;
using StreamPlatformBackend.Data;
using StreamPlatformBackend.Models.Staff;

namespace StreamPlatformBackend.Services
{
    public interface ITicketAttachmentService
    {
        Task<(int saved, string? error)> AddForAuthorAsync(int userId, long ticketId, IReadOnlyList<IFormFile> files);
        Task<(SupportTicketAttachment? file, string? error)> OpenForAuthorAsync(int userId, long ticketId, long attachmentId);
        Task<(SupportTicketAttachment? file, string? error)> OpenForStaffAsync(long ticketId, long attachmentId);
        string FullPath(string storedPath);
    }

    public sealed class TicketAttachmentService : ITicketAttachmentService
    {
        public const int MaxFilesPerTicket = 2;

        private readonly AppDbContext _db;
        private readonly IImageUploadValidator _images;
        private readonly long _maxBytes;

        public TicketAttachmentService(AppDbContext db, IImageUploadValidator images, IConfiguration configuration)
        {
            _db = db;
            _images = images;
            _maxBytes = Math.Max(1024, configuration.GetValue("Uploads:MaxImageBytes", ImageUploadValidator.DefaultMaxImageBytes));
            PrivateRoot = configuration["Uploads:PrivatePath"] ?? "/var/www/streamplatform/private";
        }

        public string PrivateRoot { get; }

        public async Task<(int saved, string? error)> AddForAuthorAsync(int userId, long ticketId, IReadOnlyList<IFormFile> files)
        {
            if (files.Count == 0)
                return (0, "Выберите файл");
            if (files.Count > MaxFilesPerTicket)
                return (0, "Можно прикрепить не больше двух файлов");

            var ticket = await _db.SupportTickets
                .Include(t => t.Attachments)
                .FirstOrDefaultAsync(t => t.Id == ticketId);
            if (ticket == null)
                return (0, "Обращение не найдено");
            if (ticket.UserId != userId)
                return (0, "Нет доступа");
            if (ticket.Attachments.Count + files.Count > MaxFilesPerTicket)
                return (0, "У обращения уже есть два файла");

            var saved = new List<(SupportTicketAttachment row, byte[] content)>();
            foreach (var file in files)
            {
                var (row, content, error) = await ReadOneAsync(ticketId, userId, file);
                if (error != null)
                    return (0, error);
                saved.Add((row!, content!));
            }

            Directory.CreateDirectory(Path.Combine(PrivateRoot, "tickets", ticketId.ToString()));
            foreach (var (row, content) in saved)
            {
                var full = FullPath(row.StoredPath);
                await File.WriteAllBytesAsync(full, content);
                _db.SupportTicketAttachments.Add(row);
            }

            await _db.SaveChangesAsync();
            return (saved.Count, null);
        }

        public async Task<(SupportTicketAttachment? file, string? error)> OpenForAuthorAsync(int userId, long ticketId, long attachmentId)
        {
            var row = await FindAsync(ticketId, attachmentId);
            if (row == null)
                return (null, "Файл не найден");
            if (row.Ticket?.UserId != userId)
                return (null, "Нет доступа");
            return (row, null);
        }

        public async Task<(SupportTicketAttachment? file, string? error)> OpenForStaffAsync(long ticketId, long attachmentId)
        {
            var row = await FindAsync(ticketId, attachmentId);
            if (row == null)
                return (null, "Файл не найден");
            return (row, null);
        }

        private async Task<SupportTicketAttachment?> FindAsync(long ticketId, long attachmentId)
        {
            return await _db.SupportTicketAttachments.AsNoTracking()
                .Include(a => a.Ticket)
                .FirstOrDefaultAsync(a => a.Id == attachmentId && a.TicketId == ticketId);
        }

        private async Task<(SupportTicketAttachment? row, byte[]? content, string? error)> ReadOneAsync(
            long ticketId, int userId, IFormFile file)
        {
            if (file.Length <= 0)
                return (null, null, "Пустой файл");
            if (file.Length > _maxBytes)
                return (null, null, "Файл больше 5 МБ");

            var original = Path.GetFileName(file.FileName);
            if (string.IsNullOrWhiteSpace(original))
                original = "file";
            if (original.Length > 180)
                original = original[^180..];

            var ext = Path.GetExtension(original).ToLowerInvariant();
            byte[] content;
            string contentType;

            if (ext == ".pdf")
            {
                await using var stream = file.OpenReadStream();
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer);
                content = buffer.ToArray();
                if (content.Length > _maxBytes)
                    return (null, null, "Файл больше 5 МБ");
                if (content.Length < 5 || content[0] != 0x25 || content[1] != 0x50 || content[2] != 0x44 || content[3] != 0x46)
                    return (null, null, "PDF не прошёл проверку");
                contentType = "application/pdf";
            }
            else
            {
                try
                {
                    var image = await _images.ValidateAsync(file);
                    content = image.Content;
                    ext = image.Extension;
                    contentType = ext switch
                    {
                        ".png" => "image/png",
                        ".webp" => "image/webp",
                        _ => "image/jpeg"
                    };
                }
                catch (ArgumentException ex)
                {
                    return (null, null, ex.Message);
                }
            }

            var storedName = $"{Guid.NewGuid():N}{ext}";
            var relative = Path.Combine("tickets", ticketId.ToString(), storedName);
            return (new SupportTicketAttachment
            {
                TicketId = ticketId,
                UploadedByUserId = userId,
                FileName = original,
                StoredPath = relative.Replace('\\', '/'),
                ContentType = contentType,
                SizeBytes = content.Length,
                CreatedAt = DateTime.UtcNow
            }, content, null);
        }

        public string FullPath(string storedPath)
        {
            var root = Path.GetFullPath(PrivateRoot);
            var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(root, storedPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidOperationException("Некорректный путь файла");
            return full;
        }
    }
}
