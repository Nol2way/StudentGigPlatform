namespace StudentGigPlatform.Models;

/// <summary>
/// Role names in one place.
/// WHY constants? [Authorize(Roles = "Admn")] with a typo compiles fine and silently locks
/// everyone out. A constant turns that mistake into a compile-time error.
/// </summary>
public static class AppRoles
{
    public const string Student = "Student";
    public const string Admin = "Admin";

    public static readonly string[] All = { Student, Admin };
}
