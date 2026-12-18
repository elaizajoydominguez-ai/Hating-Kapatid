using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HatingKapatid.Controllers
{
    [Authorize]
    public class SettingsController : Controller
    {
        public IActionResult Index() => RedirectToAction("Index", "Dashboard", new { tab = "settings" });
    }
}
