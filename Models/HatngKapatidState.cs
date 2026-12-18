using System.Collections.Concurrent;

namespace Hating_Kapatid.Models;

public class HatingKapatidState
{
    public ConcurrentDictionary<string, AccountRecord> Accounts { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public ConcurrentDictionary<string, PasswordResetRecord> ResetTokens { get; } =
        new();
}

public class AccountRecord
{
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
}

public class PasswordResetRecord
{
    public string Email { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }
}
