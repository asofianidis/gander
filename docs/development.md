# Development

You need the .NET 10 SDK and Node 24.

```bash
dotnet run --project src/Gander.Api   # API on http://localhost:5080
cd web && npm install && npm run dev  # Admin app on http://localhost:5173
```

Before you open a pull request:

```bash
dotnet test                  # Backend tests, against an in-memory GitHub
cd web && npm run check      # Lint, test and build the frontend
```

## Code layout

| Path | Contents |
| --- | --- |
| `src/Gander.Api/Reviews` | Queue, prompt building, diff parsing and posting |
| `src/Gander.Api/Replies` | Answers to replies on findings |
| `src/Gander.Api/Ai` | Provider clients |
| `src/Gander.Api/GitHub` | GitHub App, webhooks and repository sync |
| `src/Gander.Api/Auth` | Accounts, access, single sign-on and activity |
| `src/Gander.Api/Alerts` | Slack and Teams messages |
| `src/Gander.Api/Analytics` | Dashboard data and reaction sync |
| `src/Gander.Api/Data` | Database, backups and removing old text |
| `web/src` | React admin app |
| `tests/Gander.Tests` | Backend tests |

## Database changes

After changing an entity, add a migration:

```bash
dotnet tool restore
dotnet ef migrations add NAME --project src/Gander.Api -o Data/Migrations
```

Migrations run when the app starts.

## Screenshots

The pictures in `docs/screenshots` come from a script, so nobody has to take them by hand. It builds the app, starts it with made-up data in a temporary folder, and visits every screen. It never contacts GitHub or a model provider. Run it after changing how a screen looks:

```bash
cd scripts/screenshots
npm install
npx playwright install chromium-headless-shell
npm start
```

Port 8080 must be free. The script stops with an error if a page logs an error or is wider than the screen. The made-up data is in `demo.mjs`, and the list of screens in `capture.mjs`. Add a new screen to [Every screen](screens.md) too.

## Releases

Open **Actions > Publish** on GitHub, press **Run workflow** and choose whether to raise the patch, minor or major version. It works out the next number, starting at `v1.0.0`, publishes an image for amd64 and arm64 as `ghcr.io/asofianidis/gander`, and creates a GitHub release with notes.

Pushing a tag such as `v1.2.3` also publishes an image, for when you want to pick the number yourself.
