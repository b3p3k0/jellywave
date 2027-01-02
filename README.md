<h1 align="center"><img src="docs/brand/header-strip.png" alt="Jellywave: Finn the jellyfish surfs towards a big sun behind the name" width="100%"></h1>

Jellywave brings internet radio to Jellyfin 12.4: [SUB/WAVE](https://github.com/perminder-klair/subwave) stations
with their DJs, shows and requests, and ordinary streams too. It adds a **Live Radio** tile to My Media: open it,
pick a station, press play.

![Jellyfin's web client with the SUB/WAVE demo playing: the station page with the current track, DJ, request box, recently played tracks, today's schedule and lyrics, the stations below, and the playing bar with Stop](docs/images/station-page.png)

- **SUB/WAVE stations** show the current track, its cover, the DJ and the show. The optional station page adds
  likes, lyrics, today's schedule, song requests and, if you like, [the station's own colours](docs/GUIDE.md#station-colours).
- **MP3, AAC and HLS streams** get a name, a logo and playback. The station page also shows the title the stream
  sends, and its cover when the stream sends one (opt-in).

**Requires Jellyfin 12.4.** Jellywave is built against 12.4 and does not load on older versions.

## Install

Sign in to Jellyfin as an administrator.

**From the plugin catalog** (recommended; Jellyfin keeps it updated):

1. Dashboard → Plugins → Repositories → add
   `https://raw.githubusercontent.com/b3p3k0/jellywave/main/manifest.json`.
2. Install **Jellywave** from the catalog.
3. Restart Jellyfin.

**Build it yourself:** see [docs/BUILD.md](docs/BUILD.md). You then install and update it by hand.

The settings live at Dashboard → Plugins → Jellywave. Before you rename the tile, read
[User guide → The tile name](docs/GUIDE.md#the-tile-name): a rename makes a new tile.

## Default stations

After the restart, open **My Media → Live Radio**, pick **SUB/WAVE demo** and press play.

A fresh install comes with five stations: the SUB/WAVE demo, KEXP (Seattle), WRUW 91.1 FM and WJCU 88.7 FM
(Cleveland college radio) and XCSB (Cleveland). To change or remove them, edit the station list on the
plugin page and press **Save**. The server fetches their logos after each restart;
[the user guide](docs/GUIDE.md#default-stations) says what else they contact.

No tile? See [Give other users access](#give-other-users-access). No sound? See
[Troubleshooting](#troubleshooting).

## Add a station

> **Use public streams only.** Any signed-in user can read a station's address, even users who can't see the
> tile, and anyone with a station's item id can play it without signing in. Keep passwords and tokens out of
> stream URLs. [Why](docs/GUIDE.md#access).

Dashboard → Plugins → Jellywave → **Stations** → **+ Add station**.

1. Paste a SUB/WAVE station's web player address, or an MP3, AAC, HLS, `.pls` or `.m3u` address that your
   Jellyfin server can reach.
2. Press **Check**. A SUB/WAVE station shows **SUB/WAVE detected**. If the address redirects, Check offers the
   new one: press **Use it**, then **Check** again.
3. Review the name and any optional fields.
4. Press **Add to list**, then **Save**. Nothing changes on the server until Save.

A station that is offline can still be added; see [the user guide](docs/GUIDE.md#adding-an-offline-station).

## Give other users access

Everyone who can see the tile sees every station in it; you can't hide one station from one user.

- **One user:** Dashboard → Users → the user → Access → Channel access, tick **Live Radio**. The Add User form
  leaves **Enable access to all channels** unticked, so new users often can't see the tile.
- **Everyone at once:** press **Add the tile to every user now** on the plugin page. This also gives it back to
  users you removed earlier. Press it again after adding users.
- **Playback:** users also need **Allow audio playback that requires transcoding** (the user's Profile → Media
  playback, on by default), because every station plays through Jellyfin. The plugin page lists users who have
  it off.

More, including what these settings don't stop: [User guide → Access](docs/GUIDE.md#access).

## Optional: the station page

While a station plays, the station page shows above the station list in the web client and the Android app, and
replaces Pause with Stop. Playback works without it.

It needs the third-party [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation)
plugin, 3.0.x (tested with 3.0.3.0):

1. Dashboard → Plugins → Repositories → add `https://www.iamparadox.dev/jellyfin/plugins/manifest.json`.
2. Install **File Transformation** and restart Jellyfin.
3. On the Jellywave plugin page, "Live panel" should read **✓ Active**.
4. Android app: force-close it and open it again. Browsers: reload.
5. Play a station and open **Live Radio** to see it.

What it shows and its limits: [User guide → Station page](docs/GUIDE.md#station-page).

## Troubleshooting

| Problem | Try |
|---|---|
| A user has no tile | Their Channel access, or **Add the tile to every user now**. Admins get no exception. |
| The tile shows but a user can't play | Check **Allow audio playback that requires transcoding** in their Profile → Media playback. |
| No station page | It shows only while a station plays, on the tile's page. Check "Live panel" on the plugin page, then reload the web client or force-close the Android app. |
| A station row says "✕ left out of the tile" | The server refuses that station; the reason follows. |
| Anything else | [User guide → Troubleshooting](docs/GUIDE.md#troubleshooting) |

## Known limitations

- **One ffmpeg per listener.** Every listener runs their own ffmpeg process and station connection on the server.
  Audio isn't throttled, so size a small server for the listeners you expect.
- **Don't seek.** Dragging the timeline restarts the stream. After 6 hours playback stops; press play again.
- **The station page relies on jellyfin-web internals**, so a jellyfin-web update can break it.

The full list, including Roku and the Android app: [User guide → Known limitations](docs/GUIDE.md#known-limitations).

## Tested on

| Plugin | Jellyfin | Client | Result | Station page | Date |
|---|---|---|---|---|---|
| 0.5.0.0 | 12.4.0 | Web client (desktop browser) | All features | Works | 2026-10-30 |
| 0.5.0.0 | 12.4.0 | Android app 2.7.3, Pixel 9 (GrapheneOS) | All features | Works | 2026-10-30 |
| 0.5.0.0 | 12.4.0 | Android app 2.7.3, Galaxy Tab S6 Lite (Android 14) | Playback, station card and Stop | Works | 2026-10-30 |
| 0.5.0.0 | 12.4.0 | Jellyfin Roku 3.1.0, Roku Express (3960X) | Tile, list and playback; no station pictures | No | 2026-10-30 |
| 0.5.0.0 | 12.4.0 | Chromecast | Not tested on 0.5.0.0 | Not tested | — |
| — | — | macOS, iOS, Windows, Android TV | Nobody has tried these; reports welcome | — | — |

## More

- [User guide](docs/GUIDE.md): every setting, the station list, the station page, limits and troubleshooting.
- [Build from source](docs/BUILD.md).
- [Security](SECURITY.md) (report vulnerabilities privately) and the [threat model](docs/THREAT-MODEL.md).
- For contributors: [design](docs/DESIGN.md), [plan](docs/dev/PLAN.md) and
  [lessons learned](docs/dev/LESSONS_LEARNED.md).

## License

MIT.
