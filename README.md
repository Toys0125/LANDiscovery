# Basis LAN Discovery

[![Validate package](https://github.com/Toys0125/LANDiscovery/actions/workflows/validate.yml/badge.svg)](https://github.com/Toys0125/LANDiscovery/actions/workflows/validate.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

Finds Basis servers on your local network. Servers on the same LAN appear in the Servers panel by
themselves, marked `(LAN)`, with their name, message of the day, player count and ping, and nobody
has to type an address. A player hosting from the Servers panel can show their session to the LAN,
and a dedicated Basis Server announces itself once the package is installed on it.

It uses mDNS/DNS-SD (multicast DNS on UDP port 5353, service type `_basisvr._udp`), the same
mechanism printers and media players use to find each other, through the MeaMod.DNS library Basis
already ships.

Basis does not include this package. It is a Basis server package, so the same folder is compiled
into the Unity client and into the server.

| Folder | Built into |
|---|---|
| `Runtime/Network/` | Unity: the `BasisLanDiscovery` assembly. Server: `BasisNetworkServer`. The announcement, browsing and wire format |
| `Runtime/Unity/` | Unity only: the LAN entries in the Servers panel and the "Show to LAN" host setting |
| `Editor/` | Unity editor only: adds the Wi-Fi multicast permissions to Android builds |
| `Server~/BasisNetworkServer/` | Server only: the package entry point and `config/landiscovery.xml` |
| `Server~/BasisServerTests/` | the server test project, so its tests run with `dotnet test` |
| `Localization/Languages/` | the package's strings; Basis registers a package's language files automatically |

## Installing

### Requirements

- Basis **`developer`** from October 16, 2026 or later, when the experimental branch's package,
  server lifecycle and Servers panel hooks were merged into it, or the experimental branch from
  October 14, 2026 (UTC). The LTS branches don't have these hooks yet. Verified against Basis
  `developer` commit
  [`6596d67f491184fe87c99151959b3e194b7c3f46`](https://github.com/BasisVR/Basis/commit/6596d67f491184fe87c99151959b3e194b7c3f46).
- Unity **6000.7.0b4** or later, matching the version required by your Basis checkout.
- The Basis packages and MeaMod.DNS listed in `vpmDependencies` in `package.json`, already embedded
  in a compatible Basis checkout. Unity's Package Manager does not resolve `vpmDependencies`;
  this package is intended for an existing Basis project, not an empty Unity project.
- The current [Basis Package Manager](https://github.com/BasisVR/BasisPackageManager) for server
  installation, and the .NET 10 SDK to build the dedicated server.

### Unity client

In Unity, open **Window > Package Management > Package Manager**, choose **Install package from
git URL** (or **Add package from git URL**), and paste:

```text
https://github.com/Toys0125/LANDiscovery.git#v0.1.1
```

The package is at the repository root; no `?path=` is needed. Install the package on every client
that should browse LAN servers. To use a local checkout, choose **Install package from disk** and
select this repository's `package.json`.

By hand, Unity: add it to `Basis/Packages/manifest.json` by its git URL, or from a local copy with a
`file:` path (relative to `Basis/Packages`):

```json
"com.basis.landiscovery": "https://github.com/Toys0125/LANDiscovery.git#v0.1.1"
```

### Dedicated server

Install it with the Basis Package Manager's Server tab, or from the command line. Replace the
example path with the root of your Basis repository (the folder containing `Basis Server`):

```
basispm --project "C:/path/to/Basis" server-install https://github.com/Toys0125/LANDiscovery.git#v0.1.1
basispm --project "C:/path/to/Basis" server-build
```

The server build restores MeaMod.DNS from NuGet by itself. To take the package out again, run
`basispm server-remove com.basis.landiscovery` and delete the Unity manifest line.

Unity and the dedicated server are separate installation targets: adding a Unity manifest entry
does not install the package into a standalone server.

### Basis package registry

The repository can be installed directly before it is listed on [basisvr.org/packages](https://basisvr.org/packages/).
To request a listing, choose **Submit a package** and use
`https://github.com/Toys0125/LANDiscovery.git`. A listing requires acceptance by
the BasisVR/BasisPackageManager maintainers.

## Dedicated servers

An installed server announces itself as soon as it starts. `config/landiscovery.xml` is written on
first start and has one setting:

```xml
<Enabled>true</Enabled>
```

Set it to `false` to keep the package installed without announcing. It is read when the server
starts and again whenever the configuration is applied (the console `/config` command, the admin
panel), which is also when a changed server name, MOTD or password requirement reaches the LAN.

The announcement carries the server name, MOTD, port, network stacks, the company and product names
clients must match, and whether a password is needed. It never carries the password. Multicast does
not cross routers, so the announcement stays on the local network; a server in Docker only reaches
the LAN with host networking.

## Hosting from the Servers panel

The host settings (Servers panel, the host card's Edit button) gain **Show to LAN**, off by
default. While it is on, a session hosted from that panel is announced to the LAN; turning it off
while hosting withdraws the announcement straight away.

## Joining

- LAN servers appear while they keep answering and drop out a few seconds after they stop or shut
  down. They are never chosen for auto connect, so the next launch still reconnects to your last
  saved server.
- Only servers this client can join are listed: the same company and product name, and at least
  one network stack this client has installed.
- A server that needs a password is first tried with the standard default password. If it rejects
  that, the Servers panel asks for the password and connects again.

## Platforms

Windows, Linux, macOS and Android (including Quest). Android builds take a Wi-Fi multicast lock
while browsing; the `Editor/` build step adds `ACCESS_WIFI_STATE` and
`CHANGE_WIFI_MULTICAST_STATE` to the manifest. Web builds are excluded (browsers cannot use
multicast). iOS needs Apple's multicast networking entitlement before an app may browse with raw
multicast sockets.

## What it relies on in Basis

Basis code does not reference this package. It plugs into these hooks:

| Hook | Used for |
|---|---|
| `NetworkServer.ServerStarted`, `ConfigurationApplied`, `ServerStopping` | announcing for exactly as long as a server (dedicated or hosted) runs, and refreshing the announcement after a configuration change |
| `BasisServerDirectoryRegistry` and `ServerDirectoryEntry.CanAutoConnect` | the LAN entries in the Servers panel, kept out of auto connect |
| `BasisNetworkCommons.RejectKind_PasswordRejected` and `BasisConnectionService.PasswordRequired` | asking for a password when the server rejects one |
| `ServersProvider.HostSettingsBuilders` | the Show to LAN toggle |
| `IServerDirectorySource.DisplayName` | the `(LAN)` badge on its entries |

## Credits

LAN discovery was first written by [Toys0125](https://github.com/Toys0125) in BasisVR/Basis pull
request #957. This package reworks that work as a standalone package on top of the current Basis
server package and Servers panel hooks.

The imported package credits MR LUKE B DOOLAN and Toys0125. Both copyright notices and the
original Unity asset GUIDs are preserved.

## Development and checks

Run the package checks with Python 3.12 or later:

```text
python "Tools~/validate_package.py"
```

To compile the shared networking code for `netstandard2.1` and run the package's server tests,
use PowerShell 7 with compatible Basis and Basis Package Manager source checkouts:

```powershell
pwsh -File "Tools~/Test-Server.ps1" -BasisRoot "C:/src/Basis" -PackageManagerRoot "C:/src/BasisPackageManager"
```

The script installs this local package into the specified Basis Server; use a development checkout.
CI uses pinned upstream commits and runs these checks on Windows and Linux. It does not run Unity
or test discovery between physical devices. For a release, also check browsing, hosting, joining,
password prompts and Android multicast permissions in Unity and on the target devices.

Release history is in [CHANGELOG.md](CHANGELOG.md). Push a `v<package.json version>` tag to run the
release workflow, which validates the version and publishes a source ZIP.

## License

MIT licensed; see `LICENSE`. Third-party notices are in `THIRD-PARTY-NOTICES.md`.
