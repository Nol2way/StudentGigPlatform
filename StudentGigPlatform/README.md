# GigSwap – Student Gig & Skill Exchange (ASP.NET Core MVC, .NET 8)

## Database: MySQL

The app uses **MySQL** through the Pomelo EF Core provider (`Pomelo.EntityFrameworkCore.MySql`).
By default it connects to `localhost:3307`, database `studentgig`, user `studentgig`.

One-time setup (run as MySQL `root`):

```sql
CREATE DATABASE IF NOT EXISTS studentgig CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
CREATE USER IF NOT EXISTS 'studentgig'@'localhost' IDENTIFIED BY '<choose a password>';
GRANT ALL PRIVILEGES ON studentgig.* TO 'studentgig'@'localhost';
```

The password is **never** stored in `appsettings.json`. Give the app the full connection string with:

```powershell
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=localhost;Port=3307;Database=studentgig;User=studentgig;Password=<password>;"
```

(In production, use the `ConnectionStrings__DefaultConnection` environment variable instead.)
`Database:ServerVersion` in `appsettings.json` tells EF which MySQL features it may use (default `8.0.40-mysql`).

Database-level safeguards (they hold even if the C# code had a bug):

* `CHECK` constraints: no negative credit/Test Money balance, reward > 0, currency must be credits or Test Money.
* At most one escrow hold and one payout per gig: MySQL has no filtered indexes, so `TransactionHistories` has two
  STORED generated columns (`HoldGigId`, `PayoutGigId`) that contain the GigId only for those rows, each with a
  UNIQUE index (`UX_TransactionHistories_*`).
* Transactions retry automatically on transient errors such as an InnoDB deadlock (`EnableRetryOnFailure`).

## Run

```powershell
dotnet tool restore            # or: dotnet tool install -g dotnet-ef --version 8.0.11
dotnet run
```

On startup the app applies migrations (creating the tables in MySQL) and the `Student` and `Admin` roles.
In Development it also creates these demo accounts:

| Email                  | Password     | Roles           |
|------------------------|--------------|-----------------|
| Student1@student.test  | `Password1!` | Student         |
| Student2@student.test  | `Password1!` | Student         |
| admin@student.test     | `Password1!` | Student, Admin  |

Every account, including the demo ones, starts with **0 credits** (`DataSeeder.DemoCredits`). An admin can grant
credits from the admin dashboard, and anyone can add Test Money from the wallet page.

Use two browsers (or one normal window and one private window) to try post → apply → accept → chat → complete.

## Layout

| Folder            | Responsibility |
|-------------------|----------------|
| `Models/`         | EF Core entities + `ApplicationDbContext` |
| `ViewModels/`     | DTOs passed to views (views never see entities) |
| `Services/`       | Return `ServiceResult` with an error key; controllers translate it. Business rules + all EF Core access: `GigService` (queries, apply), `GigTransactionService` (escrow via `IDbContextTransaction`), `ChatService`, `AdminService`, `ApplicationUserManager` (auto Student role, blocks deleting accounts with history), `AllowedEmailDomainValidator`. Commands that change data take the DTOs in `GigCommands.cs`, never a ViewModel |
| `Controllers/`    | HTTP only: `GigController`, `AdminController` (`[Authorize(Roles = "Admin")]`) |
| `Hubs/`           | SignalR `GigChatHub` (delegates to `IChatService`) |
| `Views/`          | Razor UI |
| `ViewComponents/` | Navbar credit badge |
| `Data/`           | Seeder: migrations, roles, demo users |

## Escrow rules

* **Admin grant** (admin dashboard → Grant credits): the only way credits are created, logged as `AdminGrant`.
  New accounts get nothing, so creating throwaway accounts creates no money.
* **Post a gig**: the reward is debited from the requester and logged as `EscrowHold`.
* **Complete**: the reward is credited to the provider and logged as `EscrowRelease`.
* **Cancel** (only while Open): the reward is refunded to the requester and logged as `EscrowRefund`.
* **Withdraw** (provider, only while In Progress): the gig becomes Cancelled and the reward is refunded to the requester.
* **Admin resolve** (only while In Progress, from the admin dashboard): pay the provider or refund the requester.
  This is the way out when the requester never confirms or the provider disappears, so credits can never stay in escrow forever.

Each of these runs in a single EF Core transaction, using conditional `UPDATE ... WHERE` statements,
so overspending, double payouts and double accepts can't happen even when requests run concurrently.

Other safeguards:

* The wallet column is never written when a `User` entity is saved (`ApplicationDbContext`), so Identity
  updating a user (password, role, profile) cannot overwrite a balance that changed in the meantime.
* "Post gig" forms carry a one-time token (`SubmissionGuard`), so a double-click cannot create two gigs.
* The admin dashboard audits the money supply: wallets + escrow must equal the sum of all grants,
  and every balance must equal the sum of that user's ledger rows.

## Money wallet safeguards (Test Money)

The platform has two ways to pay a reward: **credits** and **Test Money** (simulated Baht that users top up
themselves). There is no real-money wallet; the database refuses currency value 1 (the removed Real Money).


* Controllers only see `IPaymentService` (balances, history, Test Money top-up). Escrow movements live on
  `IMoneyEscrow`, which only `GigTransactionService` receives, and every escrow call re-checks the gig row
  (currency, amount, recipient, status) and must run inside the gig's transaction.
* The database allows at most one escrow hold and one payout per gig (`UX_TransactionHistories_*` indexes).
* Test Money top-ups are limited to `Payment:TopUpsPerMinute` per user (default 10).
* The admin dashboard audits Test Money: wallets + escrow = topped up, and balance = sum(ledger) per user.

## Registration rules and email (`appsettings.json`)

Optional, off by default. They restrict who can sign up (credits are already safe without them).

* `Registration:AllowedEmailDomains`: e.g. `["your-university.ac.th"]`. Empty allows any domain. If you set it,
  also allow `"student.test"` in `appsettings.Development.json` so the demo accounts can still be created.
* `Registration:RequireConfirmedEmail`: `true` = users must click the link emailed to them before they can log in.
* `Smtp`: set `Host` and `FromAddress` (plus `Port`, `EnableSsl`, `UserName`) to send real emails. Keep the
  password out of the file: `dotnet user-secrets set "Smtp:Password" "..."` or the `Smtp__Password` environment variable.
  Without SMTP the confirmation link is shown on screen instead, which does not prove the mailbox is real.

## Switching to another database

1. Replace the `Pomelo.EntityFrameworkCore.MySql` package with the provider you want (e.g. `Microsoft.EntityFrameworkCore.SqlServer`).
2. In `Program.cs`, replace `UseMySql(...)` and update the connection string.
3. In `ApplicationDbContext`, rewrite the MySQL-specific SQL (the backtick-quoted generated columns).
4. Delete `Migrations/`, then run `dotnet ef migrations add InitialCreate`.
