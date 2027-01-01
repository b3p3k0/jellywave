# Build Jellywave yourself

Most people should install from the plugin catalog (see the [README](../README.md#install)), so Jellyfin keeps
the plugin updated. Build it yourself to run a change of your own, or a commit that isn't released yet.

## You need

- Bash and Git (on Windows, use WSL)
- The .NET 10 SDK
- `jq` and `zip`
- Node.js, only for the page tests

## Build

```bash
git clone https://github.com/b3p3k0/jellywave.git
cd jellywave
scripts/build.sh
```

The build makes a plugin folder, `dist/Jellywave_<version>/`, and a zip of the same files next to it. Both hold
`Jellyfin.Plugin.Jellywave.dll`, `meta.json` and `thumb.png`. The version comes from `Directory.Build.props`. A
local build never changes `manifest.json`; the release workflow does that.

## Install by hand

1. Stop Jellyfin.
2. Find Jellyfin's `plugins` folder:

   | Jellyfin install | Plugins folder |
   |---|---|
   | Debian or Ubuntu package | `/var/lib/jellyfin/plugins/` |
   | Official Docker image | `plugins/` inside the folder you mount at `/config` |
   | Anything else | `plugins/` in Jellyfin's [data directory](https://jellyfin.org/docs/general/administration/configuration/) |

3. Move any existing `Jellywave_<version>` folder out of it. Leave `plugins/configurations` alone: your settings
   live there.
4. Copy the new `dist/Jellywave_<version>/` folder into `plugins`. Jellyfin's user must be able to read it (on the
   Debian package, the user `jellyfin`).
5. Start Jellyfin. Jellywave shows under Dashboard → Plugins.

Updates: if the Jellywave repository is also listed under Dashboard → Plugins → Repositories, Jellyfin can replace
your build with a newer catalog release. Without it, nothing updates a hand-installed plugin.

## Tests

```bash
dotnet test Jellyfin.Plugin.Jellywave.Tests -c Release       # unit tests
node Jellyfin.Plugin.Jellywave.Tests/js/configPage.test.js   # plugin page script (plain node)
node Jellyfin.Plugin.Jellywave.Tests/js/stationPage.test.js  # station page script (plain node)
scripts/check-manifest.sh                                    # plugin id, version and Jellyfin version agree
```

`check-manifest.sh` compares the plugin id, version and target Jellyfin version across the source, `build.yaml`,
the project files and `manifest.json`. Between releases the source version may be ahead of the manifest.

Warnings are errors: the build runs StyleCop and the .NET analyzers. How releases are made is in
[DESIGN → Packaging](DESIGN.md#packaging).
