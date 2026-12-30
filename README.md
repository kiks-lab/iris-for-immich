# Iris for Immich

**An unofficial native Windows desktop app for [Immich](https://immich.app), the self-hosted photo and video library.** · [Lire en français](README.fr.md)

Iris shows your Immich library in a real Windows app (WinUI 3, C#, .NET 10): no browser, no web view.

**[Download the latest version](https://github.com/kiks-lab/iris-for-immich/releases/latest)** (Windows 10 and 11, 64-bit, nothing to install)

![An album open in Iris](docs/album.jpg)

> **Before you start**
> - Iris speaks **English and French**. It follows the language of Windows; you can change it in Settings.
> - This is a personal project, shared as it is.
> - Iris is not made or endorsed by the Immich team.
> - Keep a backup of your photos, as [Immich itself advises](https://docs.immich.app/administration/backup-and-restore).

## What it does

- **Browse**: timeline, memories, favourites, archive, people, places, tags, map, screenshots and videos.
- **Search**: by description, text inside photos, person, place, camera, date and file name.
- **Albums**: tick several to merge, export or delete them; duplicate, share, pin to the side menu, drop photos onto them.
- **Send**: drag files in, paste them, or let Iris watch folders and back them up.
- **Take out**: drag a photo to any other app, copy it, open it with another program or export originals.
- **Edit**: crop, rotate and flip, stored by Immich without touching the original.
- **Tidy up**: duplicates, similar photos, trash, locked folder.
- **Manage**: shared links and API keys.

![The albums page](docs/albums.jpg)

## What you need

- Windows 10 version 2004 or later, or Windows 11, 64-bit (x64)
- An Immich 3.x server, with an e-mail and password account (no OAuth sign-in yet)

Iris was built against Immich 3.4.2. Immich 4 has not been tested yet.

## Install

1. Download the `.zip` from the [latest release](https://github.com/kiks-lab/iris-for-immich/releases/latest).
2. Extract the whole folder, then open `Iris.exe`.
3. Enter your Immich server address, e-mail and password.

The app is not signed, so Windows may show a warning the first time: choose **More info**, then **Run anyway**. On a PC where Smart App Control is on, Windows can block it completely.

To update, close Iris and replace the folder: your settings are kept. Starting Iris with Windows only works with the installed version described below.

## Build it

```powershell
git clone https://github.com/kiks-lab/iris-for-immich.git
cd iris-for-immich
powershell -ExecutionPolicy Bypass -File .\iris.ps1 lancer
```

The first run downloads the .NET 10 kit and the libraries into the `.outils` folder, then builds and opens Iris. Nothing is installed on your PC.

To get an installed app in the Start menu:

```powershell
powershell -ExecutionPolicy Bypass -File .\iris.ps1 paquet
powershell -ExecutionPolicy Bypass -File .\iris.ps1 installer
```

`paquet` creates a signing certificate on your own PC, and `installer` asks Windows to trust it (administrator prompt, once). Never install a certificate sent by someone you don't know.

## Security and privacy

- Your password is never saved. The session token is kept in the Windows Credential Locker.
- Over plain `http://`, Iris only sends the token on networks you have marked as your own. Anywhere else it uses your `https://` address.
- No telemetry. Iris talks to your Immich server, and to OpenStreetMap for the map background when you open the map.
- Thumbnails and recent originals are cached on your PC, without extra encryption. A photo from the locked folder is only written there if you copy, drag or open it, and is wiped when the folder locks again.

Found a security problem? Please report it privately through the **Security** tab of this repository rather than in a public issue.

## Project layout

| Path | What it is |
|---|---|
| `Iris/` | The app. `Immich.cs` is the hand-written API client. |
| `Iris.Verif/` | Quick checks that need no interface: `.\iris.ps1 verifier` |
| `iris.ps1` | Build, check, package and install (`.\iris.ps1 zip` makes the release file) |

The code comments are in French. The code was written with Claude, Anthropic's AI, directed and tested in daily use by the author.

## Licence

[AGPL-3.0](LICENSE), like Immich. Map data © [OpenStreetMap contributors](https://www.openstreetmap.org/copyright).
