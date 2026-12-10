# Syncify

Syncify keeps its owner's YouTube and Spotify playlists in sync: YouTube → Spotify first, then Spotify → YouTube, with a "Sync now" button that brings a linked playlist up to date.

It is a single-user personal tool (one owner with Spotify Premium), not a public service. There are no user accounts or multi-tenant features.

## Repository layout

```
src/
  Syncify.Api                    ASP.NET Core API (composition root, endpoints)
  Syncify.Application            Use cases: import, sync, review
  Syncify.Domain                 Entities and track-matching rules (no dependencies)
  Syncify.Infrastructure         Postgres, Spotify and YouTube clients, background jobs
tests/
  Syncify.Domain.Tests           Title parsing and matching rules
  Syncify.Application.Tests      Use cases, with fake Spotify and YouTube clients
  Syncify.Infrastructure.Tests   HTTP clients against WireMock fakes (recorded YouTube responses, synthetic
                                 Spotify responses); persistence against real Postgres in Docker (Testcontainers)
  Syncify.Api.Tests              HTTP endpoints through the real app, against Testcontainers Postgres and a WireMock
                                 Spotify
  Syncify.TestSupport            Helpers shared by the test projects (the Postgres container fixture)
web/                             Next.js dashboard
```

## Requirements

- .NET 10 SDK
- Node.js 22
- Docker (for Postgres)

## Run locally

```powershell
docker compose up -d
dotnet run --project src/Syncify.Api
```

Postgres must be running before the API starts: the API applies database migrations automatically on startup. The Docker Postgres listens on `127.0.0.1:5433`, not the default 5432, so it doesn't clash with a locally installed Postgres and isn't reachable from the network. The local connection string is in `src/Syncify.Api/appsettings.Development.json` and matches `docker-compose.yml`.

The API runs on `http://127.0.0.1:5050`. Spotify only accepts loopback IP redirect URIs, not `localhost`, so the API uses `127.0.0.1`.

- Health check: `http://127.0.0.1:5050/health`
- API reference (Development only): `http://127.0.0.1:5050/scalar`

In another terminal:

```powershell
cd web
npm install
npm run dev
```

Open `http://localhost:3000`.

## Secrets

Secrets never go in `appsettings*.json`. Use user secrets for local development:

```powershell
dotnet user-secrets set "Spotify:ClientId" "<value>" --project src/Syncify.Api
```

## Connect Spotify

1. In the [Spotify developer dashboard](https://developer.spotify.com/dashboard), open the app and add the redirect URI `http://127.0.0.1:5050/auth/spotify/callback` exactly (Spotify rejects `localhost`).
2. Set `Spotify:ClientId` and `Spotify:ClientSecret` in user secrets (see above). The login itself uses PKCE and sends no secret; catalog search still needs it.
3. Start Postgres and the API, then open `http://127.0.0.1:5050/auth/spotify/login` in a browser and approve the app. Spotify returns to the API, which redirects to the dashboard with `?spotify=connected`, `denied` or `error`.
4. Check `http://127.0.0.1:5050/auth/spotify/status`. `reconnectSoon` turns true 14 days before the login expires: Spotify refresh tokens last 180 days and refreshing does not extend them, so log in again then. `DELETE /auth/spotify` disconnects and deletes the stored account and all sync data.

## Link and sync a playlist

Until the dashboard can do it, use the API reference at `http://127.0.0.1:5050/scalar` (the "Playlists" endpoints), with Spotify connected first (see above).

1. **Link**: `POST /playlists` with `{ "youTubeLink": "https://www.youtube.com/playlist?list=..." }`. Syncify creates a private Spotify playlist with the same name and returns the link (`201`; `200` with the existing link if the YouTube playlist is linked already). The YouTube playlist must be **public or unlisted**: Syncify reads YouTube with an API key, without a Google login, so it cannot see private playlists. Linking does not sync.
2. **Sync now**: `POST /playlists/{id}/sync` queues a sync (`202`) that runs in the background, one at a time. It adds the matched tracks the Spotify playlist doesn't have yet and never removes anything. A large playlist takes minutes, because Spotify searches are paced at about two per second.
3. **Follow it**: `GET /playlists/{id}` (or `GET /playlists` for all) shows `state` (`Idle`, `Queued` or `Running`) and, once it is idle again, `lastRun` with the outcome and counts.

If Spotify rate limits a run, the run stops and keeps what it did; `retryNotBefore` says when "Sync now" is accepted again (until then it answers `429` with `Retry-After`). The next run carries on where the last one stopped. Stopping the API stops a running sync the same way; nothing is restarted automatically.

**Unlink**: `DELETE /playlists/{id}` stops the link's sync and deletes the link and its sync data. It does **not** delete the Spotify playlist: it stays in your Spotify account with the tracks it has.

## Privacy

[PRIVACY.md](PRIVACY.md) says what Syncify stores, where, and how to delete it.

## Roadmap

1. **Matching engine** (done): normalize YouTube titles, score candidates, reject remixes, covers, live versions and similar. Covered by tests built from real playlists.
2. **YouTube → Spotify** (in progress): persistence, Spotify login, playlist writes, link a YouTube playlist to a Spotify playlist and "Sync now" (add-only, no duplicates, resumable), review of ambiguous matches.
3. **Web dashboard**: linked playlists, Sync now, review queue, sync history.
4. **Spotify → YouTube**: Google OAuth, a YouTube quota budget (about 60 new tracks a day), a resumable first sync that can span several days.

### Ideas, not planned

- Scheduled daily sync
- MCP server
- Mobile app
- AI help with parsing YouTube titles (never with Spotify data)
