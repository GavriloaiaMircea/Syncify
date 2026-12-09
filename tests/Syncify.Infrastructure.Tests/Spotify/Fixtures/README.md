# Spotify fixtures

- `search-strict.json`, `search-free-text.json`: real `GET /v1/search?type=track&limit=10&market=RO` responses for the two queries `SpotifyTrackFinder` builds for "Leo de la Izvoare - Dacă dragostea era pe bani". Each was recorded with the field-filtered query and the free-text query for that song.
- `token.json`: the client-credentials token response format, with a fake token.
- `user-token.json`, `me.json`: recorded 2026-12-09 in one live login with the owner (Authorization Code with PKCE): the `POST /api/token` code-exchange response and `GET /v1/me` read with the new user token. Sanitized before they were saved: the access and refresh tokens, `account_id`, `display_name`, `id` (and the `href`, `uri` and profile URL built from it) and the profile image URLs are obvious fakes. Everything else (`token_type`, `expires_in`, the granted `scope`, image sizes, field order) is as Spotify sent it. The authorization code never reached a file.
- `Errors/invalid-grant.json`: documented, not recorded: the OAuth error Spotify returns for a code that expired or was already used.
- `Errors/invalid-limit.json`: recorded (`limit=50`). `Errors/invalid-client.json`: the documented accounts-service error for wrong credentials.

- `Errors/quota-exceeded.json`, `Errors/rate-limited.json`: documented, not recorded. The two 429 bodies from [Quotas & Rate Limits](https://developer.spotify.com/documentation/web-api/concepts/rate-limits-personal) (checked 2026-12-08): `"reason": "QUOTA_EXCEEDED"` when the developer account's quota is used up, no reason for a short rate limit. Recording one would mean exhausting the quota.

Tests set the `Retry-After` header of a 429 directly.
