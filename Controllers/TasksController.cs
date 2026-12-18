using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using HatingKapatid.Services;

namespace HatingKapatid.Controllers
{
    [Authorize]
    public class TasksController : Controller
    {
        private readonly global::HatingKapatid.Services.HatingKapatid _store;

        public TasksController(global::HatingKapatid.Services.HatingKapatid store) => _store = store;

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult DeleteChore([FromBody] DeleteChoreRequest request)
        {
            if (!ModelState.IsValid)
                return ValidationProblem(ModelState);

            var result = _store.DeleteChore(User.FindFirstValue(ClaimTypes.NameIdentifier)!, request.RoomId, request.ChoreId);
            if (result.IsForbidden)
                return StatusCode(StatusCodes.Status403Forbidden, new { message = result.Error });
            if (!result.Succeeded)
                return BadRequest(new { message = result.Error });
            return Ok(new { room = result.Room });
        }

        public IActionResult Index() => RedirectToAction("Index", "Dashboard", new { tab = "mytasks" });
        public IActionResult Schedule() => RedirectToAction("Index", "Dashboard", new { tab = "schedule" });
        public IActionResult Chores() => RedirectToAction("Index", "Dashboard", new { tab = "chores" });
        public IActionResult Create() => RedirectToAction("Index", "Dashboard", new { tab = "createchore" });
        public IActionResult Verify() => RedirectToAction("Index", "Dashboard", new { tab = "verify" });
        public IActionResult History() => RedirectToAction("Index", "Dashboard", new { tab = "history" });
    }

    public sealed class DeleteChoreRequest
    {
        [Required, StringLength(100)]
        public string RoomId { get; set; } = string.Empty;

        [Range(typeof(long), "1", "9223372036854775807")]
        public long ChoreId { get; set; }
    }
}
