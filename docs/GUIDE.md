# Jellywave user guide

For installation and first playback, see the [README](../README.md).

- [Access](#access)
- [Stations](#stations): default stations, adding stations, supported streams, fields, the station list
- [Settings](#settings): the Advanced section, plain stream covers, the tile name, the settings file
- [Now playing, covers and logos](#now-playing-covers-and-logos)
- [Station page](#station-page): what it shows, Stop, requests, who can use it, limits
- [Troubleshooting](#troubleshooting)
- [Known limitations](#known-limitations)

How the plugin works inside is in [DESIGN.md](DESIGN.md).

## Access

> **Tile access hides the tile; it does not lock it.** On Jellyfin 12.4 any signed-in user can read every
> station's address and play it through Jellyfin's own API, and anyone with a station's item id can play it
> without signing in. Jellyfin works this way for all media. Don't add private streams, or addresses that
> contain passwords or keys. The plugin page shows the same warning; the
> [threat model](THREAT-MODEL.md#accepted-risks) has the details.

**All stations or none.** Jellyfin decides who sees a channel, not who sees each item in it. Everyone who can see
the tile sees every station in it.

**Who sees the tile.** Each user's **Channel access** (Dashboard → Users → the user → Access; Jellyfin calls the
tile a channel). A user sees the tile if their policy allows all channels, or if their channel list includes it.
Users made on the Add User form, from a template or by a provisioning tool often have neither.

**Add the tile to every user now** (under "Who can see it" on the plugin page):

- Adds the tile once to every user who can't see it, and shows the counts (granted, already visible, blocked).
  It changes nothing else in a user's policy and never removes the tile from anyone.
- Runs only when pressed. New users don't get the tile automatically: tick **Enable access to all channels** or
  the tile on the Add User form, put the tile in your provisioning template, or press again.
- Each press also re-adds users you unticked earlier. Untick them again afterwards.
- Skips users whose block list names the tile (or an earlier tile name). Jellyfin 12.4 has no screen for block
  lists and its API ignores them, so an existing block stays until the database is edited.
- If someone saves the same user at that moment, one of the two changes can be lost
  ([threat model](THREAT-MODEL.md#accepted-risks)).

The line above the button counts who can see the tile ("4 of 6 active users can see the tile."); disabled users
are left out.

**"Allow audio playback that requires transcoding"** (Dashboard → Users → the user → Profile → Media playback,
on by default). Every station plays through Jellyfin; with this off, Jellyfin offers the user nothing playable.
A yellow line under the button lists such users (up to ten). An administrator has to switch it on in each
user's profile.

**These playback settings are not locks.** "Allow audio playback that requires transcoding" changes what clients
are offered; on a direct `/Audio/{id}/stream` request it only forces stream copy. "Allow media playback" only
hides Play in clients; the server doesn't check it.

## Stations

### Default stations

Jellywave adds five starter stations only when it has no settings file yet, that is, on a fresh install:
the SUB/WAVE demo, KEXP, WRUW 91.1 FM, WJCU 88.7 FM and XCSB. An upgrade or a reinstall keeps its own list, and a
starter you remove never comes back, even if you remove all of them.

While they are listed, the server fetches each starter's logo once after every restart, whether or not anyone
listens, and contacts the SUB/WAVE demo only while someone plays it or has its station page open. Remove the ones
you don't want.

### Adding an offline station

Check needs the station to answer. For a station that is down right now, press **Add to list** twice without a
successful Check, then **Save**. It is saved as a plain stream, with the format you enter under **Advanced:
format**. For a SUB/WAVE station, edit it and press **Check** once it is back online, or it stays a plain stream
without the SUB/WAVE features.

### Supported streams

| Stream | Supported | Notes |
|---|---|---|
| SUB/WAVE station | yes | Every feature; one or more stations |
| MP3, AAC (Icecast, Shoutcast v2, other HTTP streams) | yes | |
| HLS (`.m3u8`) | yes | Prefer the station's MP3 or AAC address if it has one. A single variant's playlist works too |
| `.pls`, `.m3u` | through Check | Check resolves them to the stream they name. Saved as the stream URL itself, they are refused |
| DASH (`.mpd`) | no | Refused |
| Shoutcast v1 (`ICY 200 OK`) | no | Check can't read it and says so |

- **Every station plays through Jellyfin.** Jellyfin's ffmpeg fetches the stream and serves each listener, so
  clients only need to reach Jellyfin. The station sees the Jellyfin server as the listener.
- Stream URLs must be `http://` or `https://`, with no `user:password@` and no `#fragment`. A `?query` is fine.
- **Never put secrets in a stream URL** (tokens, keys, passwords, in the path or the query). The stream URL is
  part of the item's playback info, which Jellyfin returns to signed-in users and API keys. The editor warns
  about query parameters named like a secret, but still lets you save, and it can't spot a secret in the path.
- For a SUB/WAVE station, paste its web player address; Check works out the base URL and the stream path. The
  stream must stay on the same host and port as the base URL, and the base URL takes no query.

### What Check shows

- The audio format (codec, bitrate, sample rate), which fills the format fields.
- **SUB/WAVE detected**, with the station's name and description filled in; or "Radio stream.", with the name
  from the stream's `icy-name` header (and genre, notes and website from `icy-genre`, `icy-description` and
  `icy-url`, when sent and the fields are empty).
- For a playlist, "Playlist read → …" and the stream it names (the first http or https entry), which is what gets
  saved. A playlist that points at another playlist is refused.
- For a redirect, "The address redirected to …; use that address" and **Use it**. Check never follows a redirect
  itself: press Use it, then Check again.
- For HLS, a note that the codec is assumed to be AAC, or why the address can't be used.

Check reads headers, a playlist's text or a SUB/WAVE station's status. It never reads the audio.

### Station fields

| Field | Stations | Notes |
|---|---|---|
| Name | all | The item is called `<name> — Live`. Blank: a plain stream is named after its host, a SUB/WAVE station "SUB/WAVE" |
| Description | SUB/WAVE | Filled by Check. The item shows it while nobody listens |
| Logo | all | **Finn scene**: one of nine pictures of Finn, picked at random so stations don't share one; **🔀 Another scene** picks again. **Link**: one still JPEG, PNG, GIF or WebP, at most 4 MB and 4096 px, downloaded by the server; if it fails, the scene shows. A SUB/WAVE station shows it while idle or when a track has no cover |
| Genre | plain | At most 60 characters, shown in the station page header |
| Notes | all | Plain text, at most 280 characters. Shown in the header; a plain stream's notes are also its item description (without `<` and `>`) |
| Website | plain | An `http(s)://` link in the header, opened in a new tab; the server never visits it. Left out if it has `user:password@` or is over 2048 characters. Non-Latin hosts show as `xn--…` |
| Advanced: format | all | Codec, container, bitrate, sample rate, channels. Check fills them |

Hints show once you type a URL or press Check.

**Changing a SUB/WAVE station's URL:** press **Check** again. If you skip Check, or Check finds a plain stream,
**Apply to list** needs a second press and warns you: the station becomes a plain stream and loses now playing,
covers, likes and requests.

### The station list

Each row has ↑/↓ to reorder (the tile follows this order), **On** (enabled), Edit and ✕ (Remove asks first). A
disabled or removed station leaves the tile. The stream format isn't in the table: Edit → **Advanced: format**.

- **Press Save before you go to another Jellyfin page.** Jellyfin doesn't warn about unsaved changes when you
  navigate away; closing or reloading the browser tab does ask. Save shows beside the list while there are
  unsaved changes, and at the bottom of the page. If it fails, the reason shows in red and your changes stay.
- **Renaming a station** renames its item on the next update. Favourites and play state are kept.
- **Reload status** asks each SUB/WAVE station once, idle ones included, if "Show what's playing" is on. A second
  press within 10 seconds shows the last results.

**The status column** shows the server's view of each saved station: green ✓ fine, yellow ⚠ or ↪ worth a look,
red ✕ not working, grey for off or normal waiting.

| Status | Station | Meaning |
|---|---|---|
| ✓ on air · 12 s ago | SUB/WAVE | Answered its last update |
| ⚠ failing: timed out (or could not connect, HTTP 503) | SUB/WAVE | The failure, with its last success |
| idle: nobody listening | SUB/WAVE | Not asked, because nobody plays it or has its page open |
| ✓ answered when checked 3 s ago · idle: nobody listening | SUB/WAVE | After Reload status |
| waiting for the first update | SUB/WAVE | Normal right after a save |
| now playing is off | SUB/WAVE | "Show what's playing" is off |
| now playing updates not running yet | SUB/WAVE | The updates haven't started |
| ✓ answered 4 min ago | Plain | The stream answered, even if its title didn't arrive in time |
| ↪ moved 4 min ago: Edit → Check → Use it to read titles | Plain | The address redirects. It plays, but shows no title until you save the new address |
| ⚠ no answer 2 h ago | Plain | Unreachable, an error, or a timeout |
| ✓ in the tile | Plain | Not read since the last restart: listed, not proven to play |
| ⚠ logo failed; retried within 30 min | Plain | The logo couldn't be used |
| ⚠ couldn't check | Any | The page couldn't fetch the status |
| disabled | Any | **On** is off |
| ✕ left out of the tile: … | Any | The server refuses the station, with the reason |

A plain stream's status comes only from reading its title: the server reads a stream only while someone plays it
with "Show what's playing" on, never reads an HLS stream, and forgets everything on a restart.

## Settings

### Advanced

**Advanced** on the plugin page is closed by default; the defaults suit most servers.

| Setting | Default | What it does |
|---|---|---|
| Tile name | Live Radio | The name in My Media. Read [the tile name](#the-tile-name) before changing it |
| Show what's playing | on | Now playing for SUB/WAVE stations, and titles for plain streams. Off: the server stops asking stations what plays and stops reading titles. Audio plays as before |
| Show the current track's cover art on the item | on | Each SUB/WAVE track's cover becomes the station's picture |
| Show cover art that plain streams send | off | See [plain stream covers](#plain-stream-covers). Needs "Show what's playing" |
| Never fetch covers from these networks | empty | See [plain stream covers](#plain-stream-covers) |
| Fetch covers from these networks anyway | empty | See [plain stream covers](#plain-stream-covers) |
| Update every (seconds) | 20 (5 to 300) | How often the server updates station items: SUB/WAVE now playing and plain stream pictures. With no SUB/WAVE station listed, or "Show what's playing" off, it runs every 30 seconds. Plain stream titles are read every 15 seconds regardless |

**"Now playing updates"** under Advanced shows whether updates run and how long the last one took: green up to
half the interval, yellow ("running slow") above half, red ("too slow") above the whole interval.

### Plain stream covers

Some streams send a picture link (`StreamUrl`) with each title. With **Show cover art that plain streams send**
on, while someone plays such a stream, the server downloads that picture and shows it instead of the logo. The
logo returns when the stream names none.

By default the server downloads these covers only from public internet addresses. It checks that the file is a
real, still image within the size limits, and never follows a redirect. The station chooses the link, so this
keeps a stream from making your server fetch things on your own network.

**Always blocked,** whatever the lists say: loopback (`localhost`, 127.0.0.0/8, ::1), link-local and cloud
metadata (169.254.0.0/16, fe80::/10), multicast, reserved, documentation and benchmarking ranges.

**Blocked unless allowed:** private addresses (10/8, 172.16/12, 192.168/16, 100.64/10, fc00::/7), the networks the
server itself is on (its interfaces and, on Linux, its directly connected routes), and Jellyfin's LAN networks
(Dashboard → Networking).

**Never fetch covers from these networks:** one address or network per line (`203.0.113.7`, `203.0.113.0/24`,
`2001:db8:1::/48`). Always refused; this list wins over the next one. Use it for networks of yours the server
can't see, such as your public IPv6 prefix when Jellyfin runs in a Docker bridge network, or your own public IPv4
address.

**Fetch covers from these networks anyway:** one per line, no wider than /8. For a station on your own network
that serves its own covers, such as an Icecast server at `192.168.1.50`. It opens only the "blocked unless
allowed" networks.

- Allow single addresses where you can. An allowed network that holds the server's own address lets a stream
  make the server fetch an image from a service on the server itself.
- **Station on the same machine as Jellyfin:** have it name its covers by the machine's network address
  (`http://192.168.1.10:8000/cover.jpg`) and allow that address. `localhost` stays blocked (and in Docker,
  `localhost` is the container). Adding the station itself by `localhost` is fine: only the cover link is checked.
- The page refuses to save a line it can't read, and names it.

**Behind a proxy:** cover downloads don't use a proxy. If your server reaches the internet only through one,
plain stream covers won't load; everything else works.

### The tile name

Two channel plugins with the same tile name share one id, and Jellywave then stops using it (a red notice says
so). A generic name like "Live Radio" makes that likelier. Whether names that differ only in case collide
depends on the server's item-id setting.

**Renaming the tile creates a new channel.** The stations become new items, so favourites and play state reset.
Users with access to all channels see the new tile at once; users who had the old tile ticked by name see
nothing until you hand their access over. Save asks before it renames. Afterwards:

1. Press **Give them access to the renamed tile** when the plugin page offers it. It copies each user's tick (and
   any block) from the old tile to the new one, once. A second press reports 0.
2. Run **Refresh Channels** (Dashboard → Scheduled Tasks, under "Internet Channels") to drop the old tile. It
   also runs once a day.

The old name is remembered, and its blocks keep applying.

### Settings file

Each save writes a new file beside the old one and swaps it in, so the file is always complete. The previous
file stays as `Jellyfin.Plugin.Jellywave.xml.previous`.

If Jellywave can't read its settings file, it keeps a copy before anything else is saved:

- The file is copied aside as `….unreadable-<UTC time>.xml` in the plugin configurations folder, the plugin runs
  on defaults, and a yellow notice names the copy. The next Save writes a fresh settings file; the copy stays.
- If the copy fails, a red notice says so and every Save is refused, so nothing is lost. Check that Jellyfin can
  read the file and write to its folder; no restart needed.

The file must be a regular file in a folder Jellyfin can write to. A single-file bind mount makes every save fail.

## Now playing, covers and logos

- **SUB/WAVE stations.** On each update the server asks each station that someone needs what is on air, writes
  the track, DJ, show and what's next into the item's description, and sets the track's cover as its picture. No
  art, or no answer: the station's logo (its link, else its Finn scene). If a track has no art, the server asks
  again after 30 minutes.
- **Only while someone listens.** A SUB/WAVE station is asked only while a user who can see the tile plays it
  (paused counts) and for 30 seconds after, or while someone had its station page open in the last minute. An
  idle station gets no automatic requests (Reload status still asks it once), and its item shows its logo and
  its Description, else its Notes, else the default text. Pressing play or opening its page asks at once.
- **Plain streams** show their logo (their link, else their Finn scene) and their notes as the description. With plain stream
  covers on, a played stream that sends a picture shows it, one update behind the title.
- **Titles for plain streams.** Most Icecast and Shoutcast streams send the current title inside the stream
  (usually "Artist - Title"). While someone plays a plain stream, the server reads it every 15 seconds: it opens
  the stream, reads up to the first title (at most about 68 KB or 8 seconds) and closes it. Some servers send the
  station's name first; the server then reads on for the track, up to about 512 KB. **Each read is a short extra
  listener**, which the station's listener count may show. The title shows on the station page only, as sent; it
  is not written to the item.
- **No titles** from HLS streams, streams without an `icy-metaint` header, and streams that send an empty title
  (many talk stations). A stream URL that redirects plays, but its title isn't read.
- Clients show new text and pictures when they reload the list or start playback. The tile in My Media shows
  the Jellywave banner. After an update from a version that showed the old wave, the server swaps in the banner
  at its next start. A picture you set on the tile yourself stays. Delete it, and the banner comes back at the
  next "Refresh Channels" run (Dashboard → Scheduled Tasks, daily by default).

## Station page

Needs File Transformation (see the [README](../README.md#optional-the-station-page)). The plugin page calls it
the "Live panel": grey "Not installed" without File Transformation, red "✕ Not active" when its registration
failed (see the server log).

### What it shows

- **A header above the stations while one plays,** on the tile's page (the tile, the top-bar entry, or the
  drawer link in the legacy layout).
  - **SUB/WAVE:** cover, track, notes, DJ with portrait and tagline, show, what's next, listener count and Stop,
    plus a like button, lyrics, today's schedule in the station's time zone, recently played and a request box.
    What the station turns off stays hidden.
  - **Plain stream:** logo, name, genre, notes, a "Now:" line, the format ("MP3 · 128 kbps"), website and Stop.
- **It follows playback.** Start another station and it switches; stop and it goes. To see another station's
  header, play that station.
- **Tap to play on phones, tablets and the Android app.** A tap on a station's picture or name starts it. A
  second tap while it starts, or on the station already playing, does nothing. ⋮ still opens Jellyfin's menu and
  a long press still selects. On a computer a click still opens the details page (use the Play button on the
  picture). Stations opened from search, a home row, or the List view open their details page.
- **SUB/WAVE:** the playing bar, the station's card and the browser's media controls follow the track every five
  seconds, on any page.
- **Plain stream:** once a title shows, the playing bar and the browser's media controls show it too, split into
  artist and title at the first " - ", and keep following it on other pages until playback stops or changes.
- A plain stream's header comes from the station list, so an edit shows within a minute.

The "Now:" line of a plain stream:

| It says | When |
|---|---|
| Querying upstream… | Playback just started, no title yet (up to 30 seconds) |
| the title, as the station sends it | The server read one |
| Delayed response: is the stream up? | 30 seconds without a title, or the stream can't be read |
| Not supplied by the station | The stream sends no titles (an HLS stream at once) |
| (no line) | "Show what's playing" is off |

### Stop instead of Pause

A live station has nothing to resume: a paused stream would play from its buffer, behind what's on air. So while
a station plays, the playing bar shows Stop, and a pause from anywhere (media keys, lock screen, notification,
the Now Playing page, a cast receiver) stops it within about a second. Play it again for what's on air now.
Music and video keep Jellyfin's pause. On phones and narrow screens, where jellyfin-web hides its own Stop,
Jellywave adds one.

Limits:

- Only where the station page runs; other apps keep their pause.
- Stop removes the playing bar; to play again, tap the station.
- Anything that pauses the player stops the station: on Android, losing audio focus even briefly (a call, a
  navigation prompt, a voice assistant); a SyncPlay group pause; pausing a device you control from the web client.

### Station colours

SUB/WAVE stations have themes: the station has one, and a show can have its own. The header can take those colours:
the show's theme while it is on air, else the station's, as the station's own player shows it.

- **Two switches.** The admin turns on "Let the live panel take a SUB/WAVE station's colours" (plugin page → Live
  panel; off by default). Then each user taps the palette button on the header to turn it on for themselves. It stays
  off until they do, and the choice is saved with their account, so it follows them to other devices.
- **What changes.** The header takes the theme's background, text and accent, and the playing bar gets a thin line in
  the accent colour. Everything else keeps Jellyfin's colours. When the show changes, the colours follow within one
  update.
- **Older TVs and browsers.** A colour the browser can't show is skipped. Without the background or text colour the
  header keeps Jellyfin's text and background colours, with an accent outline, a light accent tint and accent touches
  on the buttons, the cover and the heart. Where the browser can show none of it, the palette button doesn't appear.
- **Custom CSS and Jellyfin themes** keep working: the colours go on the header and the bar's line only, under their
  own names (`--jw-accent` and so on). To restyle them, target `.jellywave-header.jellywave-colors-full` (or
  `.jellywave-colors-accent`) and `body.jellywave-station-colors .nowPlayingBar::after`.
- **What the server asks.** While the setting is on, the server asks each SUB/WAVE station it already follows for its
  themes: about every 10 minutes, at most once a minute. Anything that isn't a plain colour (a link, a variable) is
  dropped before it reaches a browser.

### Requests

- **Everyone on the server shares the station's limits.** The server sends every request, so the station sees
  one caller: a short wait between requests, one pending at a time, a few per hour for everyone together. A "try
  again later" can be about someone else's request. Likes are shared the same way. A station that turns a
  request down answers in its own words.
- **The name is optional free text.** The box starts empty, so your Jellyfin user name never reaches the DJ unless
  you type it. Jellywave sends up to 40 characters and doesn't check it against your account.
- **The server records who sent it.** Each accepted request is logged with its request id, user id and station id
  (never the name or text), and only the sender can follow its progress. After a Jellyfin restart the page says
  the station lost track of a pending request.

### Who can use it

Signed-in users who can see the tile, parental controls included; admins get no exception. Everyone else, and
every API key, is refused by the plugin's routes, and the page shows nothing. Signing out or switching user or
server clears it. The page talks only to Jellyfin, never to a station. The status codes are in
[DESIGN.md](DESIGN.md#station-route-authorization-card-13).

### Limits

| Limit | Applies to |
|---|---|
| 60 station calls a minute (likes, lyrics, portraits, requests and their status) | each user |
| 1 song request a minute and 4 an hour, across all stations | each user |
| 10 likes a minute | each user |
| 4 calls at once per station, 16 in all, of which 4 portraits | the whole server |

Over a limit, nothing reaches the station:

- **"Try again in N s."** after "Too many requests." or "The server is busy.": wait, then repeat the action
  yourself. Text typed in the request box stays, and a song request is never sent again on its own.
- **"Asking again in N s."** or **"Checking again in N s.":** the page retries what it fetches by itself.

A station's own lower limit still wins. Counts reset when Jellyfin restarts. Like counts can lag up to 5 seconds
and request progress about 8. Audio isn't limited (see [Known limitations](#known-limitations)).

## Troubleshooting

**A user has no tile.** Check their Channel access, or press "Add the tile to every user now". A user with a block
list entry stays hidden. Admins get no exception.

**The tile shows, but a user can't play.** Check "Allow audio playback that requires transcoding" in their
Profile → Media playback; the plugin page lists users who have it off.

**A red notice: "Another plugin's tile is also called …".** Two channel plugins share the tile name, so Jellywave
stops using it: no updates, no access grants, and the station page answers 404. Change the tile name under
Advanced.

**"Tile renamed: N users could see …".** Press "Give them access to the renamed tile"
([the tile name](#the-tile-name)).

**The old tile is still listed.** Run "Refresh Channels" (Dashboard → Scheduled Tasks, under "Internet
Channels"), or wait for its daily run.

**The Live panel still says "Not checked yet" after a restart.** The station page check runs at every start. If it
never runs, someone probably removed its trigger in Dashboard → Scheduled Tasks on an older version. The task is
hidden now, so remove the saved trigger instead: delete `ScheduledTasks/ee0dc3e0-8bc1-d33d-7487-f055cf36d7e1.js` in
Jellyfin's configuration folder (`/etc/jellyfin` on Debian and Ubuntu, `/config/config` in the official Docker
image), then restart.

**"✕ left out of the tile: …".** The server refuses that station (a duplicate id, a URL it doesn't allow); the
reason follows. Other stations are unaffected.

**"↪ moved" on a plain stream.** The address redirects: Jellyfin plays it, the title reader doesn't follow. Edit →
Check → Use it → Check → Apply to list, then Save.

**A logo or cover doesn't show.** One still JPEG, PNG, GIF or WebP, at most 4 MB and 4096 px. Animated images
are refused (a small file can hold hundreds of frames for Jellyfin to decode), and so is a JPEG with more than
100 scans. A refused cover shows the station's logo instead (its link, else its Finn scene); a
refused logo shows "⚠ logo failed; retried within 30 min". For plain stream covers, also see
[plain stream covers](#plain-stream-covers).

**An HLS station stalls.** ffmpeg opens every variant a master playlist lists, so a dead or mixed variant can
stall playback. Use the station's MP3 or AAC address.

**Check can't read a stream.** It may be Shoutcast v1 (`ICY 200 OK`). Try the station's Shoutcast v2 or Icecast
address.

**The station page doesn't show.** It shows only while a station plays, on the tile's page. If "Live panel" reads
"✓ Active", reload the web client. Android app: force-close it; if that doesn't help, Android Settings → Apps →
Jellyfin → Storage → Clear cache (not Clear data, which signs you out). Other apps have no station page. A user
who can't see the tile gets no header.

**"Too many requests." or "The server is busy."** The page says when to try again ([limits](#limits)).

**"Not saved" beside Save.** Read the reason beside it, fix that, and save again; your edits stay on the page. If
it is about the settings file, see [settings file](#settings-file).

**"Jellywave could not read its settings file".** See [settings file](#settings-file).

**Playback stops after 6 hours.** Press play again ([known limitations](#known-limitations)).

## Known limitations

- **One ffmpeg per listener.** Each listener is a separate ffmpeg on the server with its own connection to the
  station, even on the same station. For the web client that's usually a re-encode to AAC at 256 kbps; when the
  station's codec suits the client, Jellyfin may copy the audio instead. The plugin doesn't throttle audio.
  Jellyfin's per-user settings don't stop a direct `/Audio/{id}/stream` request either: "Maximum number of
  simultaneous user sessions" applies at sign-in, and "Internet streaming bitrate limit" to clients outside the
  local network.
- **Don't seek.** Jellyfin's audio HLS has no live mode, so the plugin advertises a 6-hour runtime. The player
  shows a timeline, and dragging it restarts the stream. After 6 hours, press play again.
- **The playing bar outside the station page.** Clients copy the item when playback starts, so the bar keeps that
  track. Only the station page repaints it: SUB/WAVE on any page, a plain stream once its header has shown a
  title. Roku, Android TV and other native apps don't.
- **Names and order follow on the next update** (the update interval, or 30 seconds with no SUB/WAVE station
  listed or now playing off). A client that sorts another way (date added, random) ignores the station order.
- **No per-station visibility** ([access](#access)).
- **No station pictures on Roku.** The Roku app's source suggests it drops the picture of every audio item in a
  grid. The tile, list and playback work.
- **The station page uses jellyfin-web internals** that can change between releases. It is built to do nothing
  rather than break the client when that happens.
- **Android app (2.7.3), audio then a video in the app's own player** (the default in the app's settings). The
  app's player never tells the page the video started or ended
  ([jellyfin-web#8900](https://github.com/jellyfin/jellyfin-web/issues/8900)). Without the station page, the next
  play of anything fails silently and a stale playing bar stays until the app is restarted. The web player, an
  external player, or SyncPlay avoid it.

  With the station page, Jellywave clears the stuck player 5 seconds after you press Play on the video, or on
  your first tap or page change from 3 seconds on. Back in under 5 seconds, the old bar shows until then; a tap
  in the first 3 seconds still fails, so tap again.
