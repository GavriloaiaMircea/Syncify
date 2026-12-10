# Spotify fixtures

Every file here is synthetic: written by hand from the [Spotify Web API reference](https://developer.spotify.com/documentation/web-api) (checked 2026-12-10, including the February 2026 changes), with made-up names, IDs, tokens and URLs. None of them is a Spotify response. Spotify's Developer Terms (effective 2027-01-07) forbid keeping copies of Spotify Content (IV.3.1) and giving it to AI tools (IV.4.1); its documentation and API references may be. So Spotify responses are never saved as fixtures; live checks report only status codes and counts.

Made-up IDs are 22 base62 characters like real ones: `fakeTrack0000000000001`, `fakeArtist000000000001`, `fakeAlbum0000000000001`, `fakePlaylistId00000001`. URIs and open.spotify.com URLs are built from them.

- `search-free-text.json`: `GET /v1/search?type=track&limit=10&market=RO` with ten playable tracks: several artists per track, a remix, a live version, an acoustic version, a compilation, the same title by another artist, and `next`/`total` for more pages. Albums have no images.
- `search-strict.json`: the same search with a field-filtered query: the first track of the free-text page and one track with `"is_playable": false` and a `market` restriction, which the client leaves out.
- `token.json`: the client-credentials token response.
- `user-token.json`, `me.json`: the code-exchange response (Authorization Code with PKCE) and `GET /v1/me`.
- `user-token-refresh.json`: a refresh response without a new refresh token. Tests of rotation use the documented response with one inline.
- `Playlists/create.json`, `Playlists/add-items.json`, `Playlists/items.json`: `POST /v1/me/playlists` (the playlist's tracks are under `items`), `POST /v1/playlists/{id}/items`, and `GET /v1/playlists/{id}/items?fields=next,items(item(uri))` with two tracks of `search-free-text.json` (tracks are under `items[].item`).
- `Errors/invalid-grant.json`: the OAuth error for a code that expired or was already used.
- `Errors/invalid-limit.json`: the error for a `limit` above 10. `Errors/invalid-client.json`: the accounts-service error for wrong credentials.
- `Errors/quota-exceeded.json`, `Errors/rate-limited.json`: the two 429 bodies from [Quotas & Rate Limits](https://developer.spotify.com/documentation/web-api/concepts/rate-limits-personal): `"reason": "QUOTA_EXCEEDED"` when the developer account's quota is used up, no reason for a short rate limit.

Tests set the `Retry-After` header of a 429 directly.
