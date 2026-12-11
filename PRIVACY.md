# Privacy

Syncify is a personal tool. Its owner runs it on their own machine for their own YouTube and Spotify accounts. It is not a public service and has no other users.

## What is stored

Everything is kept in the local Postgres database that Syncify runs against (in Docker on the owner's machine):

- **Spotify connection**: the Spotify account ID and display name returned at login, the refresh token (encrypted with ASP.NET Core Data Protection, whose keys are kept in the same database), the permissions granted and when they were granted.
- **Linked playlists**: the YouTube playlist ID, the ID of the Spotify playlist it syncs into, when the link was made, a summary of the last sync run (when it started and finished, how it ended, and how many videos were added, matched, left for review, not found, unavailable or still to search) and, after Spotify rate limited a run, the time before which it is not synced again.
- **Synced videos**: the YouTube video IDs already handled for each link, and when.
- **Matches**: for each YouTube video ID, whether a Spotify track was found and, if so, its Spotify track ID, and whether the owner decided it in a review. A Spotify track ID is kept only while a linked playlist has synced that video, or the owner accepted it and a linked playlist that contains the video has not added it yet; see "Deleting your data".
- **Review snapshots**: for each video awaiting review (the matcher found a likely track but was not sure), the best Spotify candidate's track ID, track name, artist names and duration, next to the video's YouTube title and channel name. Nothing else from Spotify (no album, artwork or popularity). They exist so the owner can see what they are accepting or rejecting without Syncify searching Spotify or YouTube again. With each one, which linked playlists contain the video and at what position.
  A snapshot is deleted when the owner accepts or rejects the candidate (in the same database transaction that records the answer), when no linked playlist contains the video any more (the video was removed from the YouTube playlist, or the playlist was unlinked), and on disconnect.

The queue of syncs waiting to run is kept only in memory and is gone when the app stops.

Apart from the review snapshots, no Spotify track names, artists, albums or artwork are stored. The Spotify access token is kept only in memory and is gone when the app stops.

## What is shared

Nothing. Syncify sends data only to Spotify and YouTube, to do what the owner asks. Nothing is shared with third parties, and no Spotify data is sent to AI models.

## Deleting your data

- `DELETE /playlists/{id}` unlinks one playlist: it deletes the link and its synced videos, then every stored Spotify track ID whose video no remaining link has synced or still has to add after the owner accepted it, and every review snapshot whose video no remaining link contains. Matches without a Spotify track ID (not found, or awaiting review) are kept, so those videos are not searched again; a video awaiting review whose snapshot was deleted is searched again only if a linked playlist contains it later. The Spotify playlist itself is not deleted; it stays in your Spotify account.
- `POST /review/{videoId}/accept` and `POST /review/{videoId}/reject` delete that video's review snapshot.
- `DELETE /auth/spotify` disconnects Spotify and immediately deletes the stored connection and all sync data (links, synced videos, matches and review snapshots), after dropping queued syncs and stopping a running one.
- You can also revoke Syncify's access to your Spotify account at any time at <https://www.spotify.com/account/apps/>.
- Removing the Docker volume of the local Postgres database deletes everything Syncify has stored.
