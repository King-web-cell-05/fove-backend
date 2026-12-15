# FOVE Road Sense API

ASP.NET Core (.NET 10) Web API with PostgreSQL, Entity Framework Core and ASP.NET Core Identity.

## Setup

Secrets live in .NET User Secrets, never in this repository. Run commands from the folder that contains `fove-backend.slnx`.

| Secret | Purpose |
|---|---|
| `ConnectionStrings:DefaultConnection` | PostgreSQL connection string |
| `Brevo:ApiKey`, `Brevo:SenderName`, `Brevo:SenderEmail` | Sending email |
| `EmailVerification:HashKey` | Hashing verification codes, at least 32 random characters |

The API does not start without `EmailVerification:HashKey`.

```powershell
dotnet ef database update --project fove-backend
dotnet run --project fove-backend --launch-profile http
```

The API runs at http://localhost:5282. The frontend reads that address from `NEXT_PUBLIC_API_URL`.

## Endpoints

| Method and path | Result |
|---|---|
| `POST /api/auth/register` | 201, creates an unverified account and emails a code |
| `POST /api/auth/verify-email` | 200, confirms the email |
| `POST /api/auth/resend-verification` | 202, emails a new code |

Errors use the standard problem details JSON. `detail` is safe to show to users.

## Verification rules

Codes have 6 digits, last 5 minutes, work once and allow 5 attempts. A new code can be requested after 60 seconds, at most 5 times an hour. Each IP address can make 10 auth requests a minute.

## Tests

```powershell
dotnet test
```

Tests use an in-memory SQLite database and a fake email sender. They never load User Secrets.