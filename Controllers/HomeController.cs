using Microsoft.AspNetCore.Mvc;

namespace HatingKapatid.Controllers
{
    public class HomeController : Controller
    {
        public IActionResult Index()
        {
            return RedirectToAction("Index", "Dashboard");
        }
    }
}
