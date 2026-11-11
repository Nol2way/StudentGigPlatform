using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StudentGigPlatform.Models;
using StudentGigPlatform.Services;

namespace StudentGigPlatform.Controllers;

/// <summary>
/// Admin dashboard.
///
/// WHY [Authorize(Roles = "Admin")] on the class?
///   Declarative, role-based access control applied to every action at once: a new action added
///   later is protected by default. Hiding the menu link is only cosmetic; this attribute is the
///   real security boundary. Non-admins get 403 Forbidden, anonymous users are sent to login.
/// </summary>
[Authorize(Roles = AppRoles.Admin)]
public class AdminController : Controller
{
    private readonly IAdminService _admin;

    public AdminController(IAdminService admin) => _admin = admin;

    // GET /Admin
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct) =>
        View(await _admin.GetDashboardAsync(ct));
}
