# GigSwap – Student Gig & Skill Exchange (ASP.NET Core MVC, .NET 8)

## Run

```powershell
dotnet tool restore            # or: dotnet tool install -g dotnet-ef --version 8.0.11
dotnet run
```

On startup the app applies migrations and creates the `Student` and `Admin` roles. In Development it also creates these demo accounts:

| Email               | Password    | Roles           |
|---------------------|-------------|-----------------|
| alice@student.test  | `Passw0rd!` | Student         |
| bob@student.test    | `Passw0rd!` | Student         |
| admin@student.test  | `Passw0rd!` | Student, Admin  |

Every newly registered account gets the `Student` role automatically.

Use two browsers (or one normal window and one private window) to try post → apply → accept → chat → complete.

## Layout

| Folder            | Responsibility |
|-------------------|----------------|
| `Models/`         | EF Core entities + `ApplicationDbContext` |
| `ViewModels/`     | DTOs passed to views (views never see entities) |
| `Services/`       | Business rules + all EF Core access: `GigService` (queries, apply), `GigTransactionService` (escrow via `IDbContextTransaction`), `ChatService`, `AdminService`, `ApplicationUserManager` (auto Student role) |
| `Controllers/`    | HTTP only: `GigController`, `AdminController` (`[Authorize(Roles = "Admin")]`) |
| `Hubs/`           | SignalR `GigChatHub` (delegates to `IChatService`) |
| `Views/`          | Razor UI |
| `ViewComponents/` | Navbar credit badge |
| `Data/`           | Seeder: migrations, roles, demo users |

## Escrow rules

* **Post a gig**: the reward is debited from the requester and logged as `EscrowHold`.
* **Complete**: the reward is credited to the provider and logged as `EscrowRelease`.
* **Cancel** (only while Open): the reward is refunded to the requester and logged as `EscrowRefund`.

Each of these runs in a single EF Core transaction, using conditional `UPDATE ... WHERE` statements,
so overspending, double payouts and double accepts can't happen even when requests run concurrently.

## Switching to SQL Server

1. Run `dotnet add package Microsoft.EntityFrameworkCore.SqlServer --version 8.0.11`.
2. In `Program.cs`, replace `UseSqlite` with `UseSqlServer` and update the connection string.
3. Delete `Migrations/`, then run `dotnet ef migrations add InitialCreate`.
