<div align="center">

# FOVE Road Sense API

**The server behind FOVE Road Sense, a road hazard map and navigation app for Nigeria.**

![.NET 10](https://img.shields.io/badge/.NET-10-0b2a1d)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-database-0b2a1d)
![Entity Framework Core 10](https://img.shields.io/badge/EF_Core-10-0b2a1d)
![xUnit](https://img.shields.io/badge/tests-xUnit-0b2a1d)

[Setup](#setup) · [Endpoints](#endpoints) · [Security](#security-rules) · [Admins](#admins) · [Hazard reports](#hazard-reports) · [Trips](#trips) · [Tests](#tests) · [Website](https://github.com/King-web-cell-05/fove-frontend)

</div>

## What it does

- **Accounts:** registration with email codes, sign-in with secure cookies, password reset, admin roles and suspension.
- **Hazards:** reports with photos, joining duplicates, confirmations by other drivers, and a review process with full history.
- **Trips:** routes with turns, hazards and weather on the way, for five ways of travelling.
- **Places:** search, names, photos and weather, so the website never needs a key.
- **Saved places and trips**, with push alerts about new hazards on a saved route.
- **Admin tools:** how often each reporter was right, the worst roads, hazards by state and repair times.

| Folder | Contents |
|---|---|
| `fove-backend/Controllers` | Endpoints. They check the request and choose the answer |
| `fove-backend/Services` | The rules and the work, including email, photos, places, trips and weather |
| `fove-backend/Models`, `Data` | Database tables and migrations |
| `fove-backend/DTOs` | The shapes of requests and answers |
| `fove-backend.Tests` | Automatic tests that call the real endpoints |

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

### If Windows blocks the build

Smart App Control can block freshly built files with "An Application Control policy has blocked this file". Run the API and tests in Ubuntu (WSL2) instead, from PowerShell in this folder:

```powershell
wsl -d Ubuntu -- dotnet run --project fove-backend --launch-profile http --artifacts-path /tmp/fove-run
```

```powershell
wsl -d Ubuntu -- dotnet test fove-backend.Tests --artifacts-path /tmp/fove-test
```

This needs three things:

- The `dotnet-sdk-10.0` package in Ubuntu.
- `networkingMode=mirrored` under `[wsl2]` in `%USERPROFILE%\.wslconfig`, so Ubuntu can reach PostgreSQL on Windows through `localhost`.
- A link from `~/.microsoft/usersecrets/<UserSecretsId>` to the same folder in `%APPDATA%\Microsoft\UserSecrets`.

## Endpoints

| Method and path | Result |
|---|---|
| `POST /api/auth/register` | 201, creates an unverified account and emails a code |
| `POST /api/auth/verify-email` | 200, confirms the email |
| `POST /api/auth/resend-verification` | 202, emails a new code |
| `POST /api/auth/forgot-password` | 202, emails a reset code if the email has a verified account |
| `POST /api/auth/reset-password` | 200, sets a new password with `email`, `code`, `password` and `confirmPassword` |
| `POST /api/auth/login` | 200, sets the `fove.session` cookie |
| `POST /api/auth/logout` | 204, removes the cookie |
| `GET /api/auth/me` | 200 with the signed-in user, or 401 |
| `POST /api/auth/delete-account` | 204 after deleting the signed-in account for good. Needs its `password`. 400 when that is wrong, 409 for admins and suspended accounts |
| `GET /api/reports/categories` | 200 with the hazard categories, no sign-in needed |
| `POST /api/reports` | 201, submits a hazard report |
| `GET /api/reports` | 200 with your own reports, newest first. Options: `page`, `pageSize` (up to 100), `status` |
| `GET /api/reports/{id}` | 200 with one of your own reports and its status history, or 404 |
| `POST /api/reports/{id}/photos` | 201, adds one photo. The request body is the image file itself |
| `GET /api/reports/{id}/photos/{photoId}` | 200 with a JPEG from one of your own reports, or 404 |
| `GET /api/hazards` | 200 with everyone's hazards in a map area. Needs `south`, `west`, `north`, `east`. Options: `categoryId`, `severity`, `stage` |
| `GET /api/hazards/same` | 200 with open hazards of `categoryId` within 100 m of `latitude`, `longitude` |
| `POST /api/hazards/{id}/confirmation` | 200, saves `stillThere` for the signed-in user. 409 if the hazard is resolved |
| `GET /api/places/search?q=` | 200 with up to 6 places in Nigeria, or 503. Houses without a name are included when `q` has a number |
| `GET /api/places/name` | 200 with the road or area at `latitude`, `longitude`, or 503 |
| `GET /api/places/photos` | 200 with photos of known places within 10 km, or 503 |
| `GET /api/reports/counts` | 200 with the number of your own reports at each stage |
| `GET /api/admin/hazards` | Admins only. 200 with hazards to review. Options: `stage` (`Waiting`, `MaybeFixed`, `Verified`, `Resolved`, `Rejected`), `page`, `pageSize` |
| `GET /api/admin/hazards/counts` | Admins only. 200 with the number of hazards at each stage |
| `GET /api/admin/hazards/{id}` | Admins only. 200 with every report, photo and status change of one hazard |
| `POST /api/admin/hazards/{id}/review` | Admins only. 200 after a status change or correction, or 409 if it is not allowed or someone else was first |
| `GET /api/admin/hazards/{id}/photos/{photoId}` | Admins only. 200 with a JPEG |
| `GET /api/admin/users` | Admins only. 200 with accounts, newest first. Options: `verified` (`true` or `false`), `search` (name or email), `page`, `pageSize` |
| `GET /api/admin/users/counts` | Admins only. 200 with the number of verified and unverified accounts |
| `POST /api/admin/users/{id}/suspension` | Admins only. 204 after suspending or restoring an account with `suspended`, or 409 for another admin |
| `POST /api/trips` | 200 with a trip report for `from`, `to`, `mode` and an optional `routeId`, 404 if there is no route, or 503 |
| `POST /api/trips/ahead` | 200 with what is new on the rest of a route, for someone who is travelling |
| `GET /api/places/photos/named` | 200 with photos whose title contains `name`, or 503 |
| `GET /api/weather` | 200 with the weather near `latitude`, `longitude`, or 503 |
| `GET` and `POST /api/saved/places` | 200 with your own places. A `label` that is already used gets the new place. Up to 12 |
| `DELETE /api/saved/places/{id}` | 204, or 404 |
| `GET` and `POST /api/saved/trips` | 200 with your own trips. Up to 8. 503 when no route can be worked out right now |
| `POST /api/saved/trips/{id}/alerts` | 204 after switching `alerts` on or off for this trip |
| `DELETE /api/saved/trips/{id}` | 204, or 404 |
| `GET /api/push/key` | 200 with the public key that a browser needs for alerts |
| `POST /api/push/devices`, `POST /api/push/devices/remove` | 204 after switching alerts on or off for one device |
| `POST /api/push/test` | 204 after sending a test alert to one device |
| `GET /api/admin/insights` | Admins only. 200 with totals, worst roads, states, types, severities, repair times and up to 12 months. Option: `days`, which does not change the months |
| `GET /api/admin/insights/without-state`, `POST /api/admin/insights/state` | Admins only. Fill in a state that could not be looked up |

Errors use the standard problem details JSON. `detail` is safe to show to users.

## Verification rules

Codes have 6 digits, last 5 minutes, work once and allow 5 attempts. A new code can be requested after 60 seconds, at most 5 times an hour. Each IP address can make 10 auth requests a minute.

Two more limits stop one visitor from using up the emails that everybody shares. When one is reached, the answer is 429. The counts are in memory, so a restart starts them again.

| Setting | Default | Limits |
|---|---|---|
| `EmailVerification__MaxCodesPerVisitorPerHour` | 20 | Code emails asked for from one IP address |
| `EmailVerification__MaxCodesPerDay` | 250 | Code emails for everyone in 24 hours. Keep it below the daily limit of your Brevo plan |
| `EmailVerification__CodesKeptForResets` | 50 | The part of the daily total that only password resets can use |

Password reset codes follow the same rules, but have 8 digits and last 10 minutes. A reset signs the account out everywhere, opens a locked sign-in and sends a notice by email.

Registering, and signing in before the email is verified, return an `ownerToken`. Verifying needs it together with the code. Otherwise someone could register a stranger's email again with their own password, and the stranger would confirm it. Registering again makes older tokens useless.

## Security rules

- Every endpoint needs a signed-in user unless it is marked `[AllowAnonymous]`. A test lists the open ones and fails when another is added.
- Answers are sent with `Cache-Control: no-store`.
- Emails to unverified addresses never contain text that a user typed.
- Migrations switch on row level security for every table, so a host such as Supabase cannot open them to the internet by itself. Do the same for each new table.
- Online, the API answers only requests that carry `Website:ProxyKey`, which the website adds. The website also says which address the visitor has, so each visitor has their own sign-in limit.
- Online, connect with a database user that is not a superuser.

## Hosting

`Dockerfile` builds the API for any container host. `render.yaml` sets it up on Render, which asks for the secrets. The API stops at once, and names the missing setting, when one of the required ones is empty.

| Setting | Needed | Purpose |
|---|---|---|
| `ConnectionStrings__DefaultConnection` | Yes | `Host=...;Port=5432;Database=postgres;Username=...;Password=...`. For Supabase, use the session pooler |
| `EmailVerification__HashKey` | Yes | Render creates it |
| `Website__ProxyKey` | Yes | Render creates it. Give the website the same value as `API_PROXY_KEY` |
| `PhotoStorage__SupabaseUrl`, `PhotoStorage__SupabaseKey` | Yes | Photos go to a private Supabase bucket named `report-photos`. Use a secret key |
| `Brevo__ApiKey`, `Brevo__SenderName`, `Brevo__SenderEmail` | Yes | Sending email |
| `Database__UpdateOnStart` | No | `true` applies new migrations when the API starts |
| `Admin__FirstEmail` | No | Makes this verified account an admin at the next start, only while there is no admin |

The keys that protect login cookies are kept in the database, so a restart signs nobody out. `GET /health` answers without a key, for the host.

## Sessions

Sessions use an HTTP-only cookie and end after 7 days without activity. Without "Remember me" the cookie is removed when the browser closes. Five wrong passwords lock sign-in for 5 minutes. Suspending an account or changing its security stamp ends existing sessions within a minute.

## Deleting an account

People delete their own account with their password. Wrong passwords count towards the sign-in lock. The user row, codes, roles, "Still there?" answers, saved places, saved trips and alert devices are removed, and a notice is sent by email. Hazards, reports, photos and the status history stay, but `ReporterId` and `ChangedById` become empty, so nothing links them to the person. Admins must lose the role first, so the last admin can't vanish by accident.

## Admins

Nobody can become an admin through the website. Register and verify the account as usual, then run this on the server:

```powershell
dotnet run --project fove-backend --launch-profile http -- make-admin someone@example.com
```

With Ubuntu (WSL2), put `wsl -d Ubuntu --` in front and keep your usual `--artifacts-path` before the last `--`. If the API is running, also add `--no-build` there. Use `remove-admin` to take the role away, which also ends that account's sessions within a minute.

A hazard must be verified before it can be resolved. Every status change is kept with the admin who made it.

## Hazard reports

A hazard is one real problem on a road, and can have several reports from different people. `Hazards` holds the current category, severity and status. `HazardReports` keeps what each person submitted. `HazardStatusChanges` records every status and who set it.

- Severity: `Low`, `Moderate`, `High`, `Critical`
- Status: `Submitted`, `UnderReview`, `FurtherInspection`, `Verified`, `InProgress`, `Resolved`, `Rejected`

The server sets the reporter, and every new hazard starts as `Submitted`. Locations must fall inside a rough box around Nigeria. Each user can submit 30 reports an hour.

### Several people, one hazard

Before a report is sent, the website asks whether it is one of the open hazards of the same category within 100 m. If so, the report is sent with `hazardId` and joins that hazard. A person can report each hazard once.

Anyone signed in can say whether a hazard is still there. When at least 3 people say it is fixed, and more than say it is still there, it is marked "may be fixed" and appears in the admin list `MaybeFixed`. The status only changes when an admin decides.

Reporters get an email when their hazard is verified, under repair, resolved or rejected. These emails wait in memory, so a restart loses any that were not sent yet.

### Reports that waited for a network

The website keeps a report on the phone when there is no network and sends it later. `clientId` makes sure that a report sent twice is saved once. `seenAt` says when it was written. Times in the future or more than 14 days ago are ignored.

### Trust

Trust comes from decisions that admins made: a person's reports that were verified against those that were rejected. Joining a hazard that was already verified does not count. With at least 3 decisions, 80% or more is `Trusted` and under half is `Low`. Reports from trusted people come first in the review queue. Trust never verifies a hazard, and only admins see it.

## Alerts

A new hazard is compared with saved trips that have alerts on. People whose route passes within 75 m get one push message for each hazard. A device that can't be reached is tried once more after a few seconds. To stop one stranger alarming everyone, an unchecked hazard is only announced when two people reported it or a trusted person did. Otherwise the alert waits until an admin verifies it. Low severity is never announced.

Messages are encrypted for the device (RFC 8291) and signed (RFC 8292) without an extra package. The signing key is worked out from `EmailVerification__HashKey`, so there is nothing to set up. If that value changes, devices sign up again the next time FOVE is opened. Only the real push services of Google, Apple, Mozilla and Microsoft are called. Alerts wait in memory, so a restart loses any that were not sent yet.

## Road insights

Totals always keep unchecked hazards apart from verified ones. A road's score adds up its open verified hazards, from 1 for low to 4 for critical severity. Repair time runs from the day a hazard was verified until it was marked as resolved. The state comes from Photon.

The months are in Nigerian time and start at the first report, at most 12 months back. A hazard counts as reported in the month it was first reported, and as resolved in the month an admin last marked it as resolved. Rejected hazards are left out. More reports can also mean that more people use FOVE.

## Photos

A report can have 4 photos: JPEG, PNG or WebP, up to 10 MB each. Each user can add 120 an hour. Photos can be added until the hazard is resolved or rejected.

Every upload is redrawn as a new JPEG of at most 2048 pixels, which removes GPS position, camera details and other hidden data. The original is not kept.

Files are saved in `fove-backend/App_Data/photos`, which Git ignores. Set `PhotoStorage:Path` to use another folder. Back this folder up together with the database. To use cloud storage later, add another `IPhotoStorage`.

## Map and weather

The map groups statuses into three stages: `Reported` (not checked yet), `Verified` (confirmed or being repaired) and `Resolved`. Open hazards are shown unless `stage` is given, and rejected ones never are. It returns the newest 500 in the area and only basic facts: titles, descriptions, photos and reporters stay private.

Weather comes from Open-Meteo through this API. Locations are rounded to about 11 km and answers are cached for 15 minutes. The free plan needs no key, allows 10,000 calls a day, and is for non-commercial use only. The website must credit Open-Meteo. The driving advice comes from fixed rules in `DrivingRules.cs`, not from AI.

Place search uses Photon (OpenStreetMap data) and photos come from Wikipedia articles near the place. Neither needs a key. Each photo is returned with its author and licence, and the website must show them. Before real use, set `ExternalServices:UserAgent` to the app's name and a contact address: Wikimedia asks for this. Photon's public server is for light use, so host your own copy if searches grow.

Photos of one road or place itself come from Wikimedia Commons, matched by title. Photos with a position more than 60 km away are dropped, but most have no position, so a road with a common name can still show the wrong town. No free service had street photos of Nigeria when this was written (Panoramax and KartaView were empty), so the website links to Google Street View instead.

## Trips

`mode` is `Car`, `Bus`, `Motorcycle`, `Bicycle` or `Walk`. A trip starts now, and nothing about it is saved unless the person saves the trip. The answer has the time, distance, main roads, steps with their turn, time and place on the route, open hazards within 75 m of the route, the weather at the time you reach each part, and advice from fixed rules in `TripRules.cs`.

When there are several sensible roads, `routes` holds up to three of them, the recommended one first, and `routeReason` says why. `RouteRules.cs` weighs the extra minutes against the reported hazards: a verified critical hazard is worth a 15 minute detour, a low one half a minute, and unverified ones count half. Dangerous weather makes the time in it count 40% more and weather that needs care 10%, or double that on a motorbike, a bicycle or foot. A reported flood counts double when heavy rain is expected there first. Weather is only compared when the forecast is known for every route. A recommended route is never more than 30% longer than the fastest (at least 10 and at most 60 minutes). No route is ever called safe, because FOVE only knows what people reported. `leaveTip` suggests the first full hour in the next 12 without dangerous weather on the chosen route, but never a start that puts more of the trip in the dark. Send a `routeId` from the answer to get another route in full, or to save a trip so that its alerts watch that road.

While someone drives, the website sends `POST /api/trips/ahead` every 3 minutes with the position, the rest of the route (`shape`, `minutes`) and what the driver already knows (`known`, `knownWeather`). `news` is only filled for new high or critical hazards and new dangerous weather. Only then is the route service asked, and `offer` holds another route if that saves at least 5 minutes in the same scoring and is better for hazards or weather, not just faster. The driver always decides. Nothing is saved.

Times do not include live traffic. There is no public bus timetable data for Nigeria, so a bus trip is the car route, without waiting or stops.

Routes come from the public Valhalla server, which is shared and meant for light use. The API asks one question a second and remembers answers for 30 minutes. Before publishing the app, tell the Valhalla maintainers about it as their README asks, and set `ExternalServices:ClientId`. For real traffic, host your own server and set `ExternalServices:RoutingUrl`.

## Tests

```powershell
dotnet test
```

Tests use an in-memory SQLite database and a fake email sender. They never load User Secrets.