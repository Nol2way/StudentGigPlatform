using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StudentGigPlatform.Models;
using StudentGigPlatform.Services;

namespace StudentGigPlatform.Data;

/// <summary>
/// Applies pending migrations, ensures the roles exist and (in Development) creates demo accounts
/// so the whole flow can be demonstrated immediately during the project defense.
/// Demo accounts receive their credits the same way real ones do: an AdminGrant written by the
/// escrow service, so the ledger and the "credits issued" total stay correct.
/// </summary>
public static class DataSeeder
{
    public const string DemoPassword = "Password1!";
    public const int DemoCredits = 0;

    public static async Task SeedAsync(IServiceProvider services, bool seedDemoUsers)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var credits = scope.ServiceProvider.GetRequiredService<IGigTransactionService>();

        await db.Database.MigrateAsync();

        foreach (var role in AppRoles.All)
        {
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole(role));
        }

        if (!seedDemoUsers) return;

        await EnsureUserAsync(users, credits, "Student1@student.test", "Bob");
        await EnsureUserAsync(users, credits, "Student2@student.test", "Alice");
        var admin = await EnsureUserAsync(users, credits, "admin@student.test", "Admin");

        if (!await users.IsInRoleAsync(admin, AppRoles.Admin))
            await users.AddToRoleAsync(admin, AppRoles.Admin);
    }

    private static async Task<User> EnsureUserAsync(UserManager<User> users, IGigTransactionService credits, string email, string displayName)
    {
        var existing = await users.FindByEmailAsync(email);
        if (existing is not null) return existing;

        var user = new User { UserName = email, Email = email, EmailConfirmed = true, DisplayName = displayName };
        var result = await users.CreateAsync(user, DemoPassword);   // ApplicationUserManager adds "Student"
        if (!result.Succeeded)
            throw new InvalidOperationException($"Seeding {email} failed: {string.Join("; ", result.Errors.Select(e => e.Description))}");

        // Only on first creation, so restarting the app never hands out credits twice.
        // DemoCredits = 0 means "demo accounts start empty": no grant (a grant must be at least 1).
        if (DemoCredits > 0)
        {
            var grant = await credits.GrantCreditsAsync(email, DemoCredits, "demo seed");
            if (!grant.Succeeded)
                throw new InvalidOperationException($"Seeding credits for {email} failed: {grant.Error}");
        }

        return user;
    }
}
