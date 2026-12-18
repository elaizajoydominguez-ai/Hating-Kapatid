using Hating_Kapatid.Models;
using Microsoft.AspNetCore.Identity;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;

namespace Hating_Kapatid.Services;

public class HatingKapatid
{
    private readonly HatingKapatidState _state;
    private readonly PasswordHasher<AccountRecord> _hasher = new();
    private readonly IConfiguration _configuration;

    public HatingKapatid(
        HatingKapatidState state,
        IConfiguration configuration)
    {
        _state = state;
        _configuration = configuration;
    }

    public bool Register(string fullName, string email, string password)
    {
        email = email.Trim().ToLowerInvariant();

        var account = new AccountRecord
        {
            FullName = fullName.Trim(),
            Email = email
        };

        account.PasswordHash = _hasher.HashPassword(account, password);

        return _state.Accounts.TryAdd(email, account);
    }

    public AccountRecord? Login(string email, string password)
    {
        email = email.Trim().ToLowerInvariant();

        if (!_state.Accounts.TryGetValue(email, out var account))
            return null;

        var result = _hasher.VerifyHashedPassword(
            account, account.PasswordHash, password);

        return result == PasswordVerificationResult.Failed
            ? null
            : account;
    }

    public string? CreateResetToken(string email)
    {
        email = email.Trim().ToLowerInvariant();

        if (!_state.Accounts.ContainsKey(email))
            return null;

        var token = Convert.ToBase64String(
            RandomNumberGenerator.GetBytes(32))
            .Replace("+", "-")
            .Replace("/", "_")
            .TrimEnd('=');

        var tokenHash = Convert.ToHexString(
            SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

        _state.ResetTokens[tokenHash] = new PasswordResetRecord
        {
            Email = email,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(15)
        };

        return token;
    }

    public bool ResetPassword(string email, string token, string newPassword)
    {
        email = email.Trim().ToLowerInvariant();

        var tokenHash = Convert.ToHexString(
            SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

        if (!_state.ResetTokens.TryGetValue(tokenHash, out var reset))
            return false;

        if (reset.Email != email || reset.ExpiresAtUtc < DateTime.UtcNow)
        {
            _state.ResetTokens.TryRemove(tokenHash, out _);
            return false;
        }

        if (!_state.Accounts.TryGetValue(email, out var account))
            return false;

        account.PasswordHash = _hasher.HashPassword(account, newPassword);

        _state.ResetTokens.TryRemove(tokenHash, out _);

        return true;
    }

    public async Task SendResetEmailAsync(string email, string token)
    {
        var section = _configuration.GetSection("Smtp");

        string host = section["Host"] ?? "smtp.gmail.com";
        int port = int.Parse(section["Port"] ?? "587");
        string username = section["Username"] ?? "";
        string password = section["Password"] ?? "";
        string baseUrl = _configuration["AppBaseUrl"]
            ?? "https://localhost:7000";

        if (string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("SMTP is not configured.");

        string resetUrl =
            $"{baseUrl}/Account/ResetPassword?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}";

        using var message = new MailMessage();
        message.From = new MailAddress(username);
        message.To.Add(email);
        message.Subject = "Hating Kapatid - Password Reset";
        message.Body =
            $"Hello,\n\nUse this link to reset your password:\n{resetUrl}\n\n" +
            "This link expires in 15 minutes.";

        using var smtp = new SmtpClient(host, port)
        {
            EnableSsl = true,
            Credentials = new NetworkCredential(username, password)
        };

        await smtp.SendMailAsync(message);
    }
}
