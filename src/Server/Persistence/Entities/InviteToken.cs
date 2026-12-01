namespace RssToInstapaper.Server.Persistence.Entities;

public class InviteToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string TokenHash { get; set; } = string.Empty; // SHA256 (hex) of plain token string; plain token never stored
    public Guid CreatedByUserId { get; set; }
    public ApplicationUser CreatedByUser { get; set; } = null!;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresUtc { get; set; }
    public DateTime? ConsumedUtc { get; set; }
    public Guid? ConsumedByUserId { get; set; }
}
