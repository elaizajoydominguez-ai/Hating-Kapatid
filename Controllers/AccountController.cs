using Hating_Kapatid.Models;
using Hating_Kapatid.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using System.ComponentModel.DataAnnotations;

namespace Hating_Kapatid.Controllers;

public class AccountController : Controller
{
    private readonly HatingKapatid _service;

    public AccountController(HatingKapatid service)
    {
        _service = service;
    }

    [HttpPost]
    public IActionResult Register([FromBody] RegisterRequest request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        bool registered = _service.Register(
            request.FullName, request.Email, request.Password);

        if (!registered)
            return BadRequest(new { message = "Email already exists." });

        return Ok(new { message = "Account registered successfully." });
    }

    [HttpPost]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var account = _service.Login(request.Email, request.Password);

        if (account == null)
            return Unauthorized(new { message = "Invalid email or password." });

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, account.Email),
            new(ClaimTypes.Name, account.FullName),
            new(ClaimTypes.Email, account.Email)
        };

        var identity = new ClaimsIdentity(
            claims, CookieAuthenticationDefaults.AuthenticationScheme);

        var principal = new ClaimsPrincipal(identity);

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal);

        return Ok(new { message = "Login successful." });
    }

    [HttpPost]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(
            CookieAuthenticationDefaults.AuthenticationScheme);

        return Ok(new { message = "Logged out successfully." });
    }

    [HttpPost]
    public async Task<IActionResult> ForgotPassword(
        [FromBody] ForgotPasswordRequest request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var token = _service.CreateResetToken(request.Email);

        if (token != null)
        {
            try
            {
                await _service.SendResetEmailAsync(request.Email, token);
            }
            catch
            {
                return StatusCode(500, new
                {
                    message = "Unable to send the reset email. Check SMTP settings."
                });
            }
        }

        return Ok(new
        {
            message = "If the account exists, a password reset email will be sent."
        });
    }

    [HttpPost]
    public IActionResult ResetPassword(
        [FromBody] ResetPasswordRequest request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        bool reset = _service.ResetPassword(
            request.Email, request.Token, request.NewPassword);

        if (!reset)
            return BadRequest(new
            {
                message = "Invalid or expired reset link."
            });

        return Ok(new { message = "Password changed successfully." });
    }
}

public class RegisterRequest
{
    [Required]
    public string FullName { get; set; } = "";

    [Required, EmailAddress]
    public string Email { get; set; } = "";

    [Required, MinLength(8)]
    public string Password { get; set; } = "";
}

public class LoginRequest
{
    [Required, EmailAddress]
    public string Email { get; set; } = "";

    [Required]
    public string Password { get; set; } = "";
}

public class ForgotPasswordRequest
{
    [Required, EmailAddress]
    public string Email { get; set; } = "";
}

public class ResetPasswordRequest
{
    [Required, EmailAddress]
    public string Email { get; set; } = "";

    [Required]
    public string Token { get; set; } = "";

    [Required, MinLength(8)]
    public string NewPassword { get; set; } = "";
}
