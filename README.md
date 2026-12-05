# Novera Scanner

A FiveM-focused screenshare / cheat-check tool. An admin creates a PIN; the player enters the PIN on the website, downloads the EXE and runs it. The EXE fills in the PIN with an animation, scans, and sends the results **only to the admin panel**. The player only sees "Scan complete".

```
server/NoveraServer          ASP.NET Core 10 + SQLite: two websites + API on one server
  wwwroot/site               Main site (TR/EN): sales, how it works, privacy, player PIN page
  wwwroot/panel              Admin panel: scans, reports, customization, team, sessions, management
  wwwroot/shared             Shared logo
client/NoveraScanner         WPF (.NET Framework 4.8, preinstalled on Windows 10/11): the ~150 KB scanner EXE
build.ps1                    Builds the EXE, copies it into client-bin, and builds the server
```

## Running it

```powershell
.\build.ps1 -Run
```

- Main site: http://localhost:5080 (player PIN page: `/pin.html`)
- Admin panel: http://localhost:5081
- Panel sign-in uses Discord OAuth only. Configure `Novera__DiscordClientId`, `Novera__DiscordClientSecret`, `Novera__DiscordRedirectUri`, and `Novera__DiscordSuperAdminIds` in the host. The initial super-admin Discord ID is `485731561598353418` by default; add other trusted IDs as a comma-separated list.
- Unknown Discord IDs are denied. A super admin can grant a server account access by Discord ID in Management, and an owner can invite staff by Discord ID on the Team page.

`.\build.ps1 -DevExe` builds an EXE that runs **without** admin rights, for local testing only. Use the default build (Release, which asks for admin) for real players.

Locally the two sites are split by port: 5080 is the site, 5081 is the panel. In production they are split by domain. Add the panel domain to `Novera:PanelHosts` in `appsettings.json` (e.g. `panel.noverascanner.com`) and set `Novera:PanelUrl`, which is used for the report links in Discord messages.

## Sessions

- One **session** = one scan of one player. Creating a PIN uses 1 session.
- If the PIN expires before anyone downloads it (60 min), or it is deleted before it's downloaded, the session is refunded automatically.
- Selling happens on Discord. The super admin creates a **session code** in Management → Session codes (1/3/5/7 quick buttons) and gives it to the customer. The account must first be granted access by Discord ID; the owner can then enter the code on the Sessions page.
- Packages and prices are edited in Management → Packages and shown on the main site. Leave the price empty and the site says "Price on Discord".
- The Discord invite link is set in Management → Settings. All "Buy" buttons point to it.

## Team

The server owner adds members on the Team page:

| Role | What they can do |
|---|---|
| Owner | Everything: PINs, verdicts, team, customization, Discord webhook, redeeming session codes |
| Staff | Create and delete PINs, view reports, record verdicts. Uses the team's session balance |
| Viewer | View reports only |

## Panel features

- **Customization:** Server name, logo, accent color and EXE language (TR/EN), with a live preview. Applies to newly downloaded scanners.
- **Discord webhook:** When a scan finishes, the channel gets the verdict, finding counts, HWID history and a report link.
- **Live progress:** While the player is scanning, the panel shows the percentage and the current stage.
- **HWID history:** Shows when the same PC has been scanned before, on the scans list, in the report and in the Discord message.
- **Verdict / note:** Mark a report Clean / Suspicious / Cheating; who decided and when is recorded.

## Flow

1. **Player** → `noverascanner.com/pin.html`: enters the PIN and downloads `NoveraScanner_<PIN>.exe`. When the server sends the file, it appends the PIN, server address, a one-time token and the server's branding to the end of the EXE.
2. **EXE**: fills the 6 boxes in about 2 seconds with an animation, presses "Start Scan" itself, scans, reports progress to the panel every 2 seconds, sends the report gzip-compressed, and shows "Scan complete".
3. **Admin**: the report appears on the Scans page (refreshes every 2.5 s while a scan is in progress).

PIN lifetime: 60 minutes to download; after download, 24 hours to finish the run (`appsettings.json` → `Novera`). A PIN cannot be used again once its scan is complete. Scan reports and HWID matching data are automatically deleted 30 days after receipt.

## What it checks

| Module | Contents |
|---|---|
| System | OS, HWID (hash), boot time, Secure Boot, test-signing, nointegritychecks, Prefetch off, VM, event log cleared (104/1102), new driver services (7045) |
| Process | Running processes, window titles, hashes, processes running from Temp/Downloads; loaded kernel drivers, drivers from user folders or deleted from disk |
| Memory (FiveM) | Modules loaded into FiveM/GTA processes, PE images not in the module list (manual-map trace), inline hooks on critical APIs and where they point, `memstring` signatures in private memory |
| File hash | Desktop, Downloads, Documents, Temp, AppData, FiveM `plugins`/`mods`, Recent: name + SHA-256 signature match |
| Registry | BAM, UserAssist, MUICache, Compatibility Assistant, driver services |
| Forensic records | Prefetch (with the referenced file list), Shimcache, Amcache (SHA-1), Recycle Bin |
| API analysis | Import table of unsigned EXE/DLL files: injector, driver loading, external aimbot/ESP patterns, packers |

Signatures (`keyword`, `filename`, `sha256`, `sha1`, `memstring`) are managed from the **Management** page; the EXE fetches the current list before every scan. The installed examples are only a starting point; update them with your own list.

### What it does not collect
Browser history, passwords, tokens and file contents are **not** collected. Only file paths, names, hashes and timestamps related to cheat detection are sent.

### Limitations
- SRUM is not read in this version.
- BIOS/UEFI cheats cannot be detected directly from user mode; only indirect signs are reported (Secure Boot off, test-signing, suspicious driver).
- No finding is proof of cheating on its own; make the call after looking at the whole report.

## Going live
- Deploy with the .NET 10 Docker image and run the server behind HTTPS. Set `Novera__PublicUrl` to the public API address the EXE will connect to and set `Novera__PanelUrl` to the panel address used in Discord report links. Configure only the verified reverse-proxy IPs or CIDR ranges with `Novera__TrustedProxyIps__0` / `Novera__TrustedProxyNetworks__0`; forwarded headers from all other peers are ignored.
- Back up `data/` (database + session keys).
- If the EXE is not code-signed, Windows SmartScreen/Defender may warn. Getting a code-signing certificate is recommended.
"# noverascanner" 
