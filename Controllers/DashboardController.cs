using Hating_Kapatid.Models;
using HatingKapatid.Models;
using HatingKapatid.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using System.Text.Json.Nodes;

namespace HatingKapatid.Controllers
{
    public class DashboardController : Controller
    {
        private readonly global::HatingKapatid.Services.HatingKapatid _store;

        public DashboardController(global::HatingKapatid.Services.HatingKapatid store)
        {
            _store = store;
        }

        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult Index()
        {
            return View();
        }

        [Authorize]
        [HttpGet]
        public IActionResult LoadState()
        {
            var email = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
            return Ok(new { rooms = _store.GetRoomsFor(email) });
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SaveState([FromBody] HatingKapatidState state)
        {
            if (state.Rooms.ValueKind != System.Text.Json.JsonValueKind.Array)
            {
                return BadRequest(new { message = "The submitted dorm state is invalid." });
            }

            var rooms = System.Text.Json.JsonSerializer.SerializeToNode(state.Rooms) as JsonArray;
            if (rooms == null)
            {
                return BadRequest(new { message = "The submitted dorm state is invalid." });
            }

            var email = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
            var result = _store.SaveRooms(email, rooms);
            if (result.IsForbidden)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = result.Error });
            }

            return result.Succeeded
                ? Ok(new { synced = true })
                : BadRequest(new { message = result.Error });
        }
    }
}
