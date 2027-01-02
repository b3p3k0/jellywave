# Jellywave brand sheet

Finn is Jellywave's mascot: a cartoon jellyfish who surfs, wears headphones and lives in front of a big sun. This
sheet keeps Finn and the wordmark the same everywhere. Read it before you make new art, a new banner or a new card.

The repository holds only the images it uses (below), to stay small. The full kit (the 1024 px reference image, the
cutout, the icon sizes, the scenes and the scripts that draw them) is kept outside the repository by the maintainer.

## In this repository

| File | Size | Where it is used |
|---|---|---|
| `../../Jellyfin.Plugin.Jellywave/Assets/banner.png` | 1280×720 | The plugin catalog and Dashboard → Plugins (the manifest's `imageUrl`), and the release zip's `thumb.png` |
| `../../Jellyfin.Plugin.Jellywave/Assets/tile.png` | 960×540 | The Live Radio tile in My Media (embedded in the plugin): the banner, scaled down |
| `../../Jellyfin.Plugin.Jellywave/Assets/scenes/finn-*.jpg` | 512×512 | Nine scenes (dj, drums, synth, open mic, lounge, crates, campfire, transistor, underwater), each station's picture when it has no logo link (embedded, JPEG quality 80, about 373 KB together; the 1024 px originals stay in the kit) |
| `header-strip.png` | 2400×240 | The top of the README |
| `social-card.png` | 1280×640 | GitHub repo → Settings → General → Social preview (uploaded by hand) |

![The plugin banner](../../Jellyfin.Plugin.Jellywave/Assets/banner.png)

**Banner and social card ("panel" layout).** Finn fills the card left of centre (their figure centred at 27% of the
width). A navy panel with a cream border sits at 50–96% of the width and 22–78% of the height, corner radius 7% of the
height; the wordmark and the tagline are centred in it. Jellyfin draws plugin images in wide cards cropped to fill,
about 16:9 at desktop widths, so the banner is drawn at 16:9; keep anything important away from the edges.

![The README header strip](header-strip.png)

**Header strip.** A 10:1 strip: the sun is centred behind a navy box that holds the wordmark only, and Finn surfs in
from the left, filling most of the strip's height. The 20 rays run out to every edge. This is a deliberate variation: here Finn
is not in front of the sun, as they are in the standard.

## The standard

The reference image (in the full kit) is made of three layers:

1. **The sun.** Pure geometry, so it can be redrawn at any size: 20 cream wedges and 20 navy gaps of 9° each, running
   out past the edges, and a vermilion disc with an outline in Finn's outline colour, slightly above and left of the
   point where the rays meet. That offset is part of the design.
2. **Finn and the board**, with an outline of about 1.3% of the image width.
3. **The wake and two droplets**, white with a navy outline so they read against the rays.

The sun comes from the [SUB/WAVE](https://github.com/perminder-klair/subwave) logo. Finn's shape and colours nod to
the Jellyfin logo. Neither logo appears in the art.

## Finn's rules

- **Finn is a jellyfish.** No arms, no legs, no torso, no hands, no fingers. The tips of their tentacles curl around
  whatever they hold.
- A smooth dome bell with a wavy lower edge, glossy, purple at the top fading to sky blue. Nothing on the forehead.
- Two small black oval eyes and a tiny smile.
- Purple over-ear headphones when the scene suits them. Not required.
- The surfboard and the sun appear only where they fit the scene. Never forced in.
- Flat vector cartoon: thick dark navy outlines, flat colour with light cel shading, the palette below.

## Colours

| Role | Hex | Where |
|---|---|---|
| Navy | `#0E123F` | Ray gaps, panels, wake outline |
| Cream | `#FDFBE9` | Rays, wordmark, panel border |
| Vermilion | `#F35A33` | Sun disc, tagline |
| Outline | `#02033A` | Finn's outline, disc outline, eyes |
| Bell, top | `#8E64FA` | |
| Bell, middle | `#77A5F8` | |
| Bell, bottom | `#63D5F6` | |
| Tentacles | `#32D3F6` to `#3BE8F6` | |
| Headphones | `#794FFA` | |
| Highlight | `#DDDBFB` | Shine on the bell |
| Board | `#6CD4EE` / `#41B4E2` | Light and dark side |
| Wake | `#FEFEFC` | Wake and droplets |

The Jellyfin logo gradient (`#AA5CC3` to `#00A4DC`) inspired Finn's colours, but it is not their palette: use the
table.

## Type

[Nunito](https://github.com/google/fonts/tree/main/ofl/nunito), SIL Open Font License, free to use in images and on
the web.

- **Wordmark:** "Jellywave" in Nunito Black (weight 900), cream on navy.
- **Tagline:** "Internet radio for Jellyfin" in Nunito ExtraBold (weight 800), vermilion on navy.

Vermilion on navy has enough contrast for the tagline (5.4:1; cream on navy is 17:1). Do not set long text in it.

## Making new Finn art

Text prompts alone give a slightly different Finn every time. Start from the real one instead:

1. Give an image-edit model one reference image: Finn's cutout on white.
2. Describe the scene in words. Say what the tentacles do: "long thin wavy tentacles that spread out like an
   octopus's", "each tentacle tip coiled around a drumstick". Put Finn floating over the gear rather than standing at
   it.
3. Never write "no arms" or "no hands". Naming hands puts hands in the picture.
4. Check the result against **Finn's rules** before using it.
