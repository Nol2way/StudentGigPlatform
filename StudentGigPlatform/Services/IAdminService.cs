using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Services;

/// <summary>Read-only platform statistics for administrators.</summary>
public interface IAdminService
{
    Task<AdminDashboardViewModel> GetDashboardAsync(CancellationToken ct = default);
}
