
using MailKit;
using MailKit.Security;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MimeKit;
using HatingKapatid.Services;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using HKService = global::HatingKapatid.Services.HatingKapatid;

namespace HatingKapatid.Controllers;

[Route("Account")]
public sealed class AccountController : Controller
{
    private readonly global::HatingKapatid.Services.HatingKapatid _store;
    private readonly IAntiforgery _antiforgery;

    public AccountController(global::HatingKapatid.Services.HatingKapatid store, IAntiforgery antiforgery)
    {
        _store = store;
        _antiforgery = antiforgery;
    }

    [AllowAnonymous]
    [HttpGet("AntiforgeryToken")]
    public IActionResult AntiforgeryToken()
    {
        var tokens = _antiforgery.GetAndStoreTokens(HttpContext);
        return Ok(new { token = tokens.RequestToken });
    }

    [AllowAnonymous]
    [HttpPost("Register")]
    [ValidateAntiForgeryToken]
    public IActionResult Register([FromBody] RegisterRequest request)
    {
        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var errorText = PasswordError(request.Password);

        if (errorText != "")
            return BadRequest(new { message = errorText });

        var email = request.Email.Trim().ToLowerInvariant();

        if (!_store.Register(request.Name.Trim(),
            request.Nickname.Trim(), email,
            request.Password, out var error))
        {
            return Conflict(new { message = error });
        }

        return Ok(new
        {
            message = "Account created. Sign in with your email and password."
        });
    }

    [AllowAnonymous]
    [HttpPost("Login")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var profile = _store.Authenticate(
            request.Email.Trim().ToLowerInvariant(),
            request.Password);

        if (profile == null)
        {
            return Unauthorized(new
            {
                message = "The email and password combination did not match a registered account."
            });
        }

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, profile.Email),
            new Claim(ClaimTypes.Name, profile.Email),
            new Claim("session_version",
                _store.GetSessionVersion(profile.Email) ?? "")
        };

        var identity = new ClaimsIdentity(
            claims, CookieAuthenticationDefaults.AuthenticationScheme);

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true });

        return Ok(profile);
    }

    [Authorize]
    [HttpGet("Me")]
    public IActionResult Me() =>
        _store.GetAccount(
            User.FindFirstValue(ClaimTypes.NameIdentifier)!)
            is { } profile ? Ok(profile) : Unauthorized();

    [AllowAnonymous]
    [HttpPost("RequestReset")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestReset(
        [FromBody] ResetEmail request,
        [FromServices] IConfiguration config,
        [FromServices] ILogger<AccountController> logger)
    {
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        var host = config["Smtp:Host"];
        var from = config["Smtp:From"];
        var username = config["Smtp:Username"];
        var password = config["Smtp:Password"];
        var port = config.GetValue("Smtp:Port", 465);

        if (string.IsNullOrWhiteSpace(host) ||
            string.IsNullOrWhiteSpace(from) ||
            string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrWhiteSpace(password))
        {
            return StatusCode(503, new
            {
                message = "Email delivery is not configured."
            });
        }

        var token = _store.CreateReset(request.Email.Trim());

        if (token != null)
        {
            try
            {
                var mail = new MimeMessage();

                mail.From.Add(
                    new MailboxAddress("Hating Kapatid", from));

                mail.To.Add(
                    MailboxAddress.Parse(request.Email.Trim()));

                mail.Subject = "Hating Kapatid Password Reset";

                mail.Body = new TextPart("plain")
                {
                    Text = $"Hello!\n\n" +
                           $"Your Hating Kapatid 6-digit password reset code is:\n\n" +
                           $"{token}\n\n" +
                           $"This code expires in 15 minutes.\n\n" +
                           $"If you did not request a password reset, " +
                           $"please ignore this email.\n\n" +
                           $"Hating Kapatid\n" +
                           $"Hati-hati sa gawain, walang maaalipin."
                };

                using var smtp = new MailKit.Net.Smtp.SmtpClient();

                smtp.Timeout = 30000;

                logger.LogInformation("Connecting to Gmail SMTP.");

                await smtp.ConnectAsync(
                    host, port, SecureSocketOptions.SslOnConnect);

                logger.LogInformation("SMTP connection successful.");

                await smtp.AuthenticateAsync(username, password);

                logger.LogInformation("SMTP authentication successful.");

                await smtp.SendAsync(mail);

                logger.LogInformation("Password reset email sent successfully.");

                await smtp.DisconnectAsync(true);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Password reset email delivery failed.");

                return StatusCode(503, new
                {
                    message = "Email delivery failed. Try again later."
                });
            }
        }

        return Ok(new
        {
            message = "If the account exists and the request is allowed, a code has been sent. Check your inbox or spam folder; wait 30 seconds before requesting another code."
        });
    }

    [AllowAnonymous]
    [HttpPost("ResetPassword")]
    [ValidateAntiForgeryToken]
    public IActionResult ResetPassword(
        [FromBody] ResetPasswordRequest request)
    {
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        var error = PasswordError(request.Password);

        if (error != "")
            return BadRequest(new { message = error });

        return _store.ResetPassword(
            request.Email.Trim(),
            request.Code,
            request.Password)

            ? Ok(new { message = "Password reset successfully." })

            : BadRequest(new
            {
                message = "Invalid or expired code. After 5 incorrect attempts, request a new code."
            });
    }

    private static string PasswordError(string p) =>
        string.Join(" ", new[]
        {
            p.Length < 8
                ? "Use at least 8 characters." : "",

            p.Length > 128
                ? "Use at most 128 characters." : "",

            !p.Any(char.IsUpper)
                ? "Add an uppercase letter." : "",

            !p.Any(char.IsLower)
                ? "Add a lowercase letter." : "",

            !p.Any(char.IsDigit)
                ? "Add a number." : "",

            !p.Any(c => char.IsPunctuation(c) || char.IsSymbol(c))
                ? "Add a special character." : ""

        }.Where(x => x != ""));

    [Authorize]
    [HttpPost("Logout")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(
            CookieAuthenticationDefaults.AuthenticationScheme);

        return Ok(new { signedOut = true });
    }
}

public sealed class RegisterRequest
{
    [Required, StringLength(100)]
    public string Name { get; set; } = string.Empty;

    [Required, StringLength(40)]
    public string Nickname { get; set; } = string.Empty;

    [Required, EmailAddress, StringLength(254)]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(128)]
    public string Password { get; set; } = string.Empty;
}

public sealed class LoginRequest
{
    [Required, EmailAddress, StringLength(254)]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(128)]
    public string Password { get; set; } = string.Empty;
}

public class ResetEmail
{
    [Required, EmailAddress, StringLength(254)]
    public string Email { get; set; } = "";
}

public sealed class ResetPasswordRequest : ResetEmail
{
    [Required, RegularExpression("^[0-9]{6}$", ErrorMessage = "Enter exactly 6 digits.")]
    public string Code { get; set; } = "";

    [Required, StringLength(128)]
    public string Password { get; set; } = "";
}
