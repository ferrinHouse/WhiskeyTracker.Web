using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WhiskeyTracker.Web.Services;

namespace WhiskeyTracker.Web.Pages.Stats;

public class IndexModel : PageModel
{
    private readonly StatsService _statsService;

    public IndexModel(StatsService statsService)
    {
        _statsService = statsService;
    }

    public UserStats Stats { get; set; } = new();

    public async Task<IActionResult> OnGetAsync()
    {
        var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrEmpty(userId)) return Challenge();

        Stats = await _statsService.BuildAsync(userId);
        return Page();
    }
}
