using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Life.Web.Pages;

public sealed class LoginModel : PageModel
{
    public void OnGet()
    {
    }

    /// <summary>Without JavaScript the form lands here. Signing in needs the browser's passkey API.</summary>
    public IActionResult OnPost() => RedirectToPage("/Login");
}
