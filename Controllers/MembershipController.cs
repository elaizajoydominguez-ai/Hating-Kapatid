using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using HatingKapatid.Services;

namespace HatingKapatid.Controllers;

[Authorize]
[Route("Membership")]
public sealed class MembershipController : Controller
{
    private readonly global::HatingKapatid.Services.HatingKapatid _store;

    public MembershipController(global::HatingKapatid.Services.HatingKapatid store)
    {
        _store = store;
    }

    [HttpPost("CreateRoom")]
    [ValidateAntiForgeryToken]
    public IActionResult CreateRoom([FromBody] CreateRoomRequest request)
    {
        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        return ToActionResult(_store.CreateRoom(UserEmail, request.Hall, request.Room));
    }

    [HttpPost("JoinRoom")]
    [ValidateAntiForgeryToken]
    public IActionResult JoinRoom([FromBody] JoinRoomRequest request)
    {
        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        return ToActionResult(_store.JoinRoom(UserEmail, request.Code.Trim(), request.Bed.Trim()));
    }

    [HttpPost("UpdateMember")]
    [ValidateAntiForgeryToken]
    public IActionResult UpdateMember([FromBody] UpdateMemberRequest request)
    {
        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        return ToActionResult(_store.UpdateMember(UserEmail, request.Email.Trim(), request.Bed.Trim(), request.Name.Trim(), request.Nickname.Trim()));
    }

    [HttpPost("LeaveRoom")]
    [ValidateAntiForgeryToken]
    public IActionResult LeaveRoom()
    {
        return ToActionResult(_store.LeaveRoom(UserEmail));
    }

    private string UserEmail => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    private IActionResult ToActionResult(OperationResult result)
    {
        if (result.IsForbidden)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = result.Error });
        }

        if (!result.Succeeded)
        {
            return BadRequest(new { message = result.Error });
        }

        return Ok(new { room = result.Room });
    }
}

public sealed class CreateRoomRequest
{
    [Required, StringLength(100)]
    public string Hall { get; set; } = string.Empty;

    [Required, StringLength(50)]
    public string Room { get; set; } = string.Empty;
}

public sealed class JoinRoomRequest
{
    [Required, StringLength(20)]
    public string Code { get; set; } = string.Empty;

    [Required, StringLength(40)]
    public string Bed { get; set; } = string.Empty;
}

public sealed class UpdateMemberRequest
{
    [Required, StringLength(100)] public string Name { get; set; } = "";
    [Required, StringLength(40)] public string Nickname { get; set; } = "";
    [Required, EmailAddress, StringLength(254)]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(40)]
    public string Bed { get; set; } = string.Empty;
}
