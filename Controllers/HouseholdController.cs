using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HatingKapatid.Controllers
{
    [Authorize]
    public class HouseholdController : Controller
    {
        public IActionResult Index() => RedirectToAction("Index", "Dashboard", new { tab = "members" });
    }
}
