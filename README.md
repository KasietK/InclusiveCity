# InclusiveCity

InclusiveCity is an ASP.NET Core Blazor Server app targeting .NET 8.

## Run locally

1. Install the .NET 8 SDK.
2. From this folder, run `dotnet run`.
3. Open the local URL printed by the app.
4. Open `/setup` once to create the first administrator account. Use a password with at least 12 characters. Later sign-ups receive standard user access.

The app creates `App_Data/inclusivecity.db` on first run and seeds the Qyzylorda places if the database is empty. Accounts, places, reviews, reports, favorites, and report images are stored in SQLite. Back up the database file while the app is stopped.

Accessibility details are marked as unverified until an administrator checks and saves them. The map uses OpenStreetMap tiles and needs an internet connection.

## Project structure

- `Program.cs` — app setup, cookie authentication, account endpoints
- `Services/Models.cs` — place, review, report, and user models
- `Services/Store.cs` — SQLite schema, seed data, and persistence operations
- `Services/AppState.cs` — signed-in user and per-circuit UI state
- `Services/Tr.cs` — Kazakh, Russian, and English translations
- `Components/Pages/` — app pages, including setup, account, report, and admin workflows
