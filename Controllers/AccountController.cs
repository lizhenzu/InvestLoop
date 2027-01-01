using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MyAsset.Services.Auth;

namespace MyAsset.Controllers
{
    public class AccountController : Controller
    {
        private readonly IOptionsMonitor<SiteAuthOptions> _options;
        private readonly LoginThrottle _throttle;

        public AccountController(IOptionsMonitor<SiteAuthOptions> options, LoginThrottle throttle)
        {
            _options = options;
            _throttle = throttle;
        }

        [HttpGet]
        public IActionResult Login(string? returnUrl = null)
        {
            if (!_options.CurrentValue.Enabled) return Redirect("/");
            ViewData["ReturnUrl"] = returnUrl;
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(string? password, string? returnUrl)
        {
            var opt = _options.CurrentValue;
            if (!opt.Enabled) return Redirect("/");

            ViewData["ReturnUrl"] = returnUrl;
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "?";
            var now = DateTime.UtcNow;
            if (_throttle.IsLocked(ip, now))
            {
                ViewData["Error"] = "여러 번 틀려서 잠시 막았어요. 5분 뒤에 다시 해 주세요.";
                return View();
            }
            if (!SiteAuth.SecretMatches(opt.Password, password))
            {
                _throttle.Fail(ip, now);
                ViewData["Error"] = "비밀번호가 달라요.";
                return View();
            }

            _throttle.Reset(ip);
            var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "owner") }, CookieAuthenticationDefaults.AuthenticationScheme);
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity),
                new AuthenticationProperties { IsPersistent = true });
            return Url.IsLocalUrl(returnUrl) ? Redirect(returnUrl!) : Redirect("/");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction(nameof(Login));
        }
    }
}
