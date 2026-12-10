# Syncify

Personal portfolio project: import YouTube playlists into Spotify and keep them in sync (later also Spotify → YouTube). Not a public service. Code quality and test coverage matter more than speed.

## Layout

- `src/Syncify.Domain` — entities and matching rules. Plain C#, **no package or project references**.
- `src/Syncify.Application` — use cases and the interfaces they need (`IYouTubeClient`, `ISpotifyClient`, repositories). References Domain only.
- `src/Syncify.Infrastructure` — EF Core/Postgres, Spotify and YouTube HTTP clients, background jobs. Implements Application interfaces.
- `src/Syncify.Api` — composition root and minimal-API endpoints. Endpoints only validate input and call a use case; no business logic.
- `tests/Syncify.<Project>.Tests` — one test project per source project. `tests/Syncify.TestSupport` holds helpers shared between them (the Postgres container fixture); it has no tests.
- `web/` — Next.js 16 + Tailwind 4 dashboard.

## Commands

```bash
dotnet build Syncify.slnx
dotnet test Syncify.slnx
docker compose up -d                      # Postgres
dotnet run --project src/Syncify.Api      # http://127.0.0.1:5050, docs at /scalar; applies migrations on startup
cd web && npm run lint && npm run build

dotnet tool restore                       # dotnet-ef from dotnet-tools.json
dotnet ef migrations add <Name> --project src/Syncify.Infrastructure --startup-project src/Syncify.Api --output-dir Persistence/Migrations
```

The build treats warnings as errors. Run build + tests before every commit.

## Code conventions

- File-scoped namespaces, one public type per file, `sealed` classes and `record`s by default. Small enums that only describe one type live in that type's file (e.g. `MatchStatus` and `MatchReason` in `MatchResult.cs`).
- Expected outcomes (song not found, private playlist, invalid link) are return values, not exceptions. Exceptions are for bugs and infrastructure failures.
- Async methods take a `CancellationToken`. Use `TimeProvider` instead of `DateTime.UtcNow`.
- Matching is platform-agnostic: it compares one source track against candidates, whichever platform each side is from.
- No comments that restate the code; comment only the non-obvious "why".

## Tests

- xUnit + Shouldly. Name tests `Method_Scenario_ExpectedResult`.
- Every PR adds or updates tests. Prefer `[Theory]` tables for parsing and matching rules.
- External HTTP APIs are faked with WireMock.Net using fixtures in `tests/**/Fixtures/`. YouTube fixtures are recorded real responses; Spotify fixtures are synthetic, written from the Spotify Web API reference with made-up names and IDs (Spotify Developer Terms IV.3.1 and IV.4.1). Tests never call real APIs.
- Database tests use Testcontainers (real Postgres), not the EF in-memory provider.

## Workflow

- `main` is protected: work on `feature/<name>`, `fix/<name>` or `chore/<name>` branches, merge via squash PR after CI (`backend`, `web`) passes.
- Small PRs: one roadmap step each. PR description: what, why, how it was tested.
- Commit messages: imperative summary line, then bullet points if needed.

## Secrets and external APIs

- Secrets live in `dotnet user-secrets` (project `src/Syncify.Api`): `Spotify:ClientId`, `Spotify:ClientSecret`, `YouTube:ApiKey`. Never print, log or commit them.
- YouTube is read with the API key (no Google login). Quota is 10,000 units/day: list calls cost 1, `search.list` costs 100.
- Spotify redirect URI: `http://127.0.0.1:5050/auth/spotify/callback` (Spotify rejects `localhost`).
- Spotify search (client-credentials token, no login) accepts `limit` up to 10. On the Personal tier (formerly Development Mode), at ~10 searches/second it hit short 429s every ~100 requests and then got a `Retry-After` of ~24 hours. All Spotify API calls go through `SpotifyRequestGate` (app-wide pace, default 2/s, and a shared pause on 429); never bypass it. Keep live runs small. YouTube responses may be recorded as fixtures; Spotify responses never are.

## Spotify platform rules (checked 2026-12-08)

- The app is on Spotify's Personal tier (formerly Development Mode): the owner needs Premium; at most 5 users.
- Playlists: create with `POST /me/playlists`, add tracks with `POST /playlists/{id}/items` (max 100 URIs per request), read with `GET /playlists/{id}/items` (only works for playlists the user owns or collaborates on). The old `/users/{id}/playlists` and `/playlists/{id}/tracks` paths are removed. `GET /tracks?ids=` is removed; multi-item fetches cost one quota unit per item.
- Playlist items are `items[].item` (formerly `items[].track`; confirmed live 2026-12-09). Read only what is needed with `fields`, e.g. `fields=next,items(item(uri))`. A playlist object's track list is `items`, not `tracks`.
- Calls on the user's behalf get their token from `SpotifyUserTokenService` (refreshes, saves a rotated refresh token, turns `invalid_grant` into "reconnect"); the login callback is the only other code that handles a user token. Don't cache user tokens anywhere else.
- Never retry a request automatically if Spotify may have applied it: playlist POSTs, the code exchange and the token refresh go through clients whose resilience handler retries only safe methods (`SpotifyUserApi`, `SpotifyUserAccounts`). A 429 was not applied and is retried by `SpotifyRateLimitRetries`.
- Search: `limit` at most 10, `offset + limit` at most 1000, `q` at most 250 characters. With `market`, unplayable tracks come back with `is_playable: false`.
- Quota is counted per developer account. A 429 whose body has `"reason": "QUOTA_EXCEEDED"` is never retried automatically; a plain 429 (no reason) is waited out per `Retry-After` and retried a few times at most.
- User refresh tokens expire 6 months after the user authorizes; refreshing does not extend them. A refresh response may include a new refresh token that replaces the old one: always store it. `400 invalid_grant` means the user must log in again (an expected outcome, not an exception).
- App (client-credentials) tokens are for catalog search only and cannot call `/me`. Identify the user by `account_id` from `GET /me`.
- AI-assisted development (Developer Terms IV.4): Spotify documentation and API references may be given to AI tools; Spotify Content (any response body: track, artist, album, playlist or user data, IDs included) may not. Live checks against Spotify report only status codes and counts, never response bodies; an AI session never calls `/dev/preview` or reads its output.
- Developer Terms (effective 2027-01-07, re-checked 2026-12-10): no persistent copies or databases of Spotify Content; keep data only while it is needed and delete it after. Store only what sync needs (YouTube video → Spotify track ID, the Spotify playlist ID), and only while a link uses it; keep name/artist snapshots only for tracks awaiting review and delete them once resolved. Never send Spotify data to an AI model. Delete the user's Spotify data within 5 days of disconnecting. Spotify metadata shown in the UI carries Spotify attribution and links back to Spotify; never pair the Spotify brand with another brand (e.g. next to the YouTube logo). PRIVACY.md says what is stored.

## Matching notes (from the real playlists)

Titles are mostly Romanian pop/manele, uploaded by label channels, so the channel name rarely identifies the artist. Expect `Artist - Song` with artist joiners `feat.`, `feat`, `x`, `&`, `+`, `,`, `si`/`și`, producer credits `(by X)`, Romanian and English noise (`Videoclip Oficial`, `video oficial`, `Official Video HD`), emojis, ALL CAPS and diacritics. "Not found on Spotify" is a common, valid result.
