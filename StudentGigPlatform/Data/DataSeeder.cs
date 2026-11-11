using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StudentGigPlatform.Models;

namespace StudentGigPlatform.Data;

/// <summary>
/// Applies pending migrations, ensures the roles exist and (in Development) creates demo accounts
/// so the whole flow can be demonstrated immediately during the project defense.
/// </summary>
public static class DataSeeder
{
    public const string DemoPassword = "Passw0rd!";

    public static async Task SeedAsync(IServiceProvider services, bool seedDemoUsers)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();

        await db.Database.MigrateAsync();

        foreach (var role in AppRoles.All)
        {
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole(role));
        }

        if (!seedDemoUsers) return;

        await EnsureUserAsync(users, "alice@student.test", "Alice");
        await EnsureUserAsync(users, "bob@student.test", "Bob");
        var admin = await EnsureUserAsync(users, "admin@student.test", "Admin");

        if (!await users.IsInRoleAsync(admin, AppRoles.Admin))
            await users.AddToRoleAsync(admin, AppRoles.Admin);
    }

    private static async Task<User> EnsureUserAsync(UserManager<User> users, string email, string displayName)
    {
        var existing = await users.FindByEmailAsync(email);
        if (existing is not null) return existing;

        var user = new User { UserName = email, Email = email, EmailConfirmed = true, DisplayName = displayName };
        var result = await users.CreateAsync(user, DemoPassword);   // ApplicationUserManager adds "Student"
        if (!result.Succeeded)
            throw new InvalidOperationException($"Seeding {email} failed: {string.Join("; ", result.Errors.Select(e => e.Description))}");

        return user;
    }
}
