# HomeManagement

The hub: the web UI, the REST API for the [HomeManagement.Client](../HomeManagement.Client) app and the MCP server.
It talks to devices only through the MQTT broker.
The device protocol is in [DeviceProtocol.md](DeviceProtocol.md).

It runs on an Orange Pi as the `home-management` systemd service and is reachable at `http://home-management.local`, and over [HTTPS](#https) at `https://home-management.local` or its IP address.
The IP camera UI (Frigate) is served through the hub at `http://home-management.local:8080` and `https://home-management.local:8443`, see [Cameras](#cameras).

## Deploy

Run from this folder:

```powershell
.\deploy.ps1
```

The script:

1. Publishes the hub for `linux-arm64`.
2. Replaces the published `appsettings.json` with `appsettings.Development.json`, which holds the hub's secrets and is not committed.
3. Copies the output to `~/Projects/HomeManagement.new` on the hub, `vladislav@home-management.local` by default; another one is `.\deploy.ps1 -Target user@host`.
4. Runs `install.sh` there, which issues the [HTTPS](#https) certificate, writes the `home-management` systemd unit for the user it runs as, swaps the folders and starts the service.

The first deploy on a new system creates the service, so there is nothing to set up by hand.
The hub needs .NET in `~/.dotnet` or on the `PATH`.
The database is in `~/.local/share/HomeManagement/home_management.db`, so it is kept between deploys.

The service runs as the deploying user and listens on ports 80 and 443 with `CAP_NET_BIND_SERVICE`, not as root:

```bash
systemctl status home-management
journalctl -u home-management -f
```

`install.sh` also adds the polkit rule `/etc/polkit-1/rules.d/50-home-management.rules`, which lets that user reboot and shut down the hub without a password.
The Reboot and Shut down buttons on the Home page need it.

It also sets `net.ipv4.tcp_retries2 = 8` in `/etc/sysctl.d/90-home-management.conf`, for all connections of the machine.
Linux then gives up on a dead connection after about 100 seconds instead of 15 minutes, so Tailscale reconnects sooner after a short internet drop.

To run the hub by hand instead, after stopping the service:

```bash
cd ~/Projects/HomeManagement
~/.dotnet/dotnet HomeManagement.dll --urls http://+:5000
```

## HTTPS

No public authority issues a certificate for a private IP address or a `.local` name, so the hub has its own certificate authority (CA).
A phone or PC that trusts the CA opens `https://192.168.50.151` without a warning.
HTTP keeps working and is not redirected, for the app, MCP clients and devices that do not trust the CA.
The sign-in is separate for HTTP and HTTPS.

[certificates.sh](certificates.sh) creates the CA at the first deploy and issues the hub's certificate for `home-management.local` and the machine's LAN and Tailscale addresses.
The `home-management-certificates` timer runs it daily: it renews the certificate 30 days before it expires, or when an address changes, and restarts the hub.
The files are in `/etc/home-management` and are kept between deploys.

> [!IMPORTANT]
> `/etc/home-management/ca.key` is the secret of the CA, readable only by root.
> If it is lost, e.g. after reinstalling the system, a new CA is created and every device must trust it again.
> The CA can only sign `.local` names and private addresses, so even a stolen key cannot impersonate a public site.

### Trust the CA on a device

Do it once per device, at home.
The deploy prints the CA's SHA-256 and SHA-1 fingerprints; compare one of them before you trust the certificate, because it is downloaded over HTTP.
To see them again, run this on the hub:

```bash
openssl x509 -in /etc/home-management/ca.crt -noout -fingerprint -sha256
openssl x509 -in /etc/home-management/ca.crt -noout -fingerprint -sha1
```

Afterwards open the hub with `https://`, e.g. `https://192.168.50.151`, and update your bookmarks.
Use an IP address or `home-management.local`: the certificate does not cover the `*.ts.net` name of Tailscale.

#### iPhone and iPad

1. In Safari, open `http://192.168.50.151/home-management-ca.crt` and allow the download of the profile.
2. Open **Settings > General > VPN & Device Management** and tap **Home Management CA**.
3. Compare the SHA-256 fingerprint under **More Details**, then tap **Install**.
4. Open **Settings > General > About > Certificate Trust Settings** and turn on **Home Management CA**.
   Without this step the warning stays.

#### Windows

1. Run in PowerShell, as your own user:

   ```powershell
   Invoke-WebRequest http://192.168.50.151/home-management-ca.crt -OutFile "$env:TEMP\home-management-ca.crt" -UseBasicParsing
   Import-Certificate "$env:TEMP\home-management-ca.crt" -CertStoreLocation Cert:\CurrentUser\Root
   ```

2. Compare the thumbprint (sha1) in the security warning, then click **Yes**.
3. Close all browser windows and open the hub again.

To remove it, run `certmgr.msc` and delete **Home Management CA** under **Trusted Root Certification Authorities > Certificates**.

#### Mac

1. Download the certificate in Terminal and compare its fingerprint:

   ```bash
   curl -o /tmp/home-management-ca.crt http://192.168.50.151/home-management-ca.crt
   openssl x509 -in /tmp/home-management-ca.crt -noout -fingerprint -sha256
   ```

2. Trust it for your user; macOS asks for your password:

   ```bash
   security add-trusted-cert -r trustRoot -k ~/Library/Keychains/login.keychain-db /tmp/home-management-ca.crt
   ```

3. Quit the browser and open the hub again.

To remove it, delete **Home Management CA** from the **login** keychain in Keychain Access.

## Workflows

A workflow runs its steps one after another, when its triggers match or when someone runs it.
A step that fails does not stop the ones after it.
Unless it repeats while matched, a workflow runs again only after its triggers stopped matching.
While a device value is not known, e.g. after a restart of the hub or while the device is offline, the hub keeps what it knew, so the same value does not run the workflow again when the device reports it.

### Run history

The last run on a workflow's card opens its run history, and says so when that run failed or was interrupted.

The top of the dialog shows why the workflow does or does not run now: every trigger with its current value, and whether it matches.
Opening it changes nothing: it does not count as a check, and it sends no commands to devices.
Checks that do not start a run are not recorded, because they happen every few seconds.

Each run shows what started it, when it ran, and every step with its status, its result or its error.
The steps are saved as they were at that time, so editing the workflow does not change its old runs.
A run the hub did not finish because it stopped is marked as interrupted, and the steps it never got to are shown as not run.

The hub keeps the newest 50 runs of each workflow and deletes them together with the workflow.
Long results are shortened, and images are not stored.
If a run cannot be saved, the workflow still runs and the error is in the service log.

## Backup

The `home-management-backup` timer saves the data of the hub every night at 02:30 to `home-management-backup` on the USB disk at `/media/vladislav/MyPassport`.
If the board was off at that time, the backup runs after the next start.
[backup.sh](backup.sh) writes one archive, `home-management-<date>-<time>.tar.gz`, with these parts:

| Part | What it is |
|---|---|
| `hub` | `~/.local/share/HomeManagement`, the database; without it the backup fails |
| `keys` | `~/.aspnet/DataProtection-Keys`, the keys of the sign-in cookies |
| `analytics` | `~/.local/share/HomeManagement.Analytics`, the history; the language model is not saved |
| `certificates` | `/etc/home-management`, the certificate authority and the hub's certificate |
| `matter` | `~/Projects/matter-server`, the keys of the paired Matter devices |
| `mosquitto` | `~/Projects/mosquitto` without its logs |
| `ntfy` | `~/Projects/ntfy` |
| `frigate` | `~/Projects/frigate/config` without `model_cache`; the recordings are not saved |
| `compose` | `~/Projects/docker-compose.yml` and `ntfy.env` |
| `settings` | `appsettings*.json` of each `~/Projects/HomeManagement*` |

Databases are saved with SQLite's online backup while they are in use, and each copy is checked.
The finished archive is read back from the disk and compared before it gets its name, so a file ending with `.partial` is an interrupted backup and is deleted by the next run.

The newest backups of 7 days, 4 weeks and 6 months are kept, and also the last one that has something newer ones do not have.
Older ones are deleted only after a new backup succeeded.

A failed backup sends a phone notification through the hub's `Ntfy` settings, and so does something that was in the previous backup and is missing now.
Nothing is sent when ntfy itself does not run, so look at the log from time to time:

```bash
systemctl list-timers home-management-backup.timer
journalctl -u home-management-backup
sudo systemctl start home-management-backup   # make a backup now
```

> [!WARNING]
> The archives are not encrypted, and they hold secrets: the key of the certificate authority, the Matter keys, tokens and passwords.
> An exFAT or NTFS disk has no Linux permissions, so anyone who can read the disk, or takes it, has them all.
> The disk is also the only copy: if it is stolen or breaks together with the board, the backups are gone, so copy an archive to another safe place from time to time.

### Restore

Connect over SSH, not with the terminal of the Home page, because the restore stops the hub.

```bash
home-management-restore                             # list the backups
home-management-restore latest                      # check the newest one and show what would be restored
sudo home-management-restore latest --apply         # restore everything
sudo home-management-restore latest hub ntfy --apply   # restore only these parts
```

Instead of `latest`, use a name from the list, or the path of an archive anywhere else.

[restore.sh](restore.sh) unpacks the parts first, then stops the services and containers that use them, swaps the data and starts them again.
The replaced data stays next to the restored data with `.before-restore-<time>` in its name; delete it once everything works.
In the folder of a service, the next deploy deletes it.

### Restore to a new board

1. Install the system with the same user name, `vladislav`, because the paths in `docker-compose.yml` contain it, and the same IP address, 192.168.50.151.
   Keep the old board off: two Matter servers must not run with the same keys.
2. Install .NET in `~/.dotnet`, and Docker with its compose plugin.
3. Connect the USB disk and mount it at `/media/vladislav/MyPassport` at every start, e.g. in `/etc/fstab` with the `nofail` option.
   Check it with `findmnt /media/vladislav/MyPassport`.
4. Deploy the hub and the devices from the PC as usual.
   If the settings on the PC are lost too, copy the `settings` part of the archive to the PC first: `tar -xzf <archive> settings`.
5. Run `sudo home-management-restore latest --apply` over SSH.
   It replaces the new certificate authority with the old one, so devices keep trusting the hub, and creates the containers.
6. Download the language model again, see [Analytics](../Devices/HomeManagement.Devices.Analytics/ReadMe.md).

## Notifications

A workflow's Notify step sends its title and message to every configured channel at once.
The step fails if any channel fails, and its error names each one that did.

- Telegram: the `TelegramSettings` section, `Token` and `ChatId`.
- Phone push through the [ntfy](https://ntfy.sh) app: the `Ntfy` section, on once it is present.

The hub checks the section at start and does not start if `ServerUrl` or `Topic` is missing.

### ntfy on the hub

The ntfy server runs on the hub as the `ntfy` service of [tools/docker-compose.yml](../tools/docker-compose.yml), with its data in `~/Projects/ntfy`.
It is published on the LAN at `http://192.168.50.151:2586`, so the phone gets notifications at home without Tailscale.
`NTFY_BASE_URL` must be the exact URL the phone subscribes with, because iOS wake-ups are matched by a hash of it.

Access is deny-all: the `hub` user may only publish to the `home-management` topic, with a token, and the phone user may only read it.
For the iPhone, ntfy.sh relays a wake-up through Apple's push service; it gets a hash of the topic URL and the message ID, never the text.
The phone then fetches the text from the hub, so away from home it needs Tailscale: without it the notification only says "New message".
Turn on VPN On Demand in the Tailscale app on the iPhone, so it connects by itself.

The users, their access and the hub's token are declared in the compose file, so ntfy creates them at every start and there is nothing to set up by hand.
Access is in `NTFY_AUTH_ACCESS`; the users' password hashes and the token are secrets, in `tools/ntfy.env` next to the compose file, which is not committed.
Copy [ntfy.env.example](../tools/ntfy.env.example) to `ntfy.env` and fill it in; a password hash comes from `docker run --rm -it binwiederhier/ntfy user hash`.

The same token goes to `appsettings.Development.json`; then deploy:

```json
"Ntfy": {
  "ServerUrl": "http://192.168.50.151:2586",
  "Topic": "home-management",
  "AccessToken": "tk_..."
}
```

On the iPhone, install the ntfy app, set the default server to `http://192.168.50.151:2586`, sign in as the phone user and subscribe to `home-management`.

## History

The History page shows numeric readings of devices over the last day, week, month or 6 months.
You choose its charts: `Add chart` adds readings of a device, and the menu of a chart moves or removes it.
The charts are grouped by device, in the order of the device names, and a chart moves within its device.
The choice is the same for everyone who uses the hub, like the widgets of the home screen, and removing a chart does not delete its readings.
Next to the average, every chart has a line of the highest and of the lowest single readings, so short peaks and drops stay visible.
A gap means the device sent nothing, e.g. because it was offline.
A point covers 1 hour on the last day, 2 hours on the week, 8 hours on the month and 1 day on the 6 months; the tooltip and the table show from when to when.
Every chart can be switched to a table.

The hub does not keep the history itself: it shows what the [Analytics](../Devices/HomeManagement.Devices.Analytics) device publishes, see [History](DeviceProtocol.md#history).

## Terminal

The terminal on the Home page is a login shell of the user the service runs as, on a real pseudoterminal ([Porta.Pty](https://github.com/tomlm/Porta.Pty)).
It behaves as over SSH: `sudo` asks for a password without showing it, and Ctrl+C, colors, `nano` and `htop` work.
Anyone who can sign in to the hub can use it.

- The browser talks to it over the `/terminal` WebSocket, which needs the sign-in cookie and accepts only the hub's own pages.
- The shell belongs to the browser tab. It keeps running for 30 minutes without one, so a reload, another page or a locked phone does not interrupt a command.
- A restart of the hub, a deploy included, ends all sessions.
- Ctrl+C copies when text is selected and interrupts otherwise; Ctrl+V pastes.

The screen is [xterm.js](https://xtermjs.org) 6.0.0 with addon-fit 0.11.0, copied unchanged from the npm packages `@xterm/xterm` and `@xterm/addon-fit` to `wwwroot/lib/xterm`.
On Windows, for development, the shell is PowerShell.

## Cameras

The Frigate UI is on port 8080 (HTTP) and 8443 (HTTPS) of every address the hub UI answers on, e.g. `http://192.168.50.151:8080` or `https://192.168.50.151:8443`.
The IP address also works away from home, through the Tailscale subnet route.
The hub listens on both ports (see [install.sh](install.sh)), and the `UiHostsPorts` metadata of the Frigate route in `appsettings.json` adds them for the main host and each of `UiHosts`, see [UiHostsPortConfigFilter.cs](Infrastructure/Extensions/UiHostsPortConfigFilter.cs).
Signing in happens on the same address without the port, and the sign-in cookie is sent to every port of that address.
Set `Cameras:FrigatePublicUrl` to the address you open Frigate at, so detection snapshot links open there too; it defaults to `http://home-management.local:8080`.

The hub's own name, `home-management.local`, is published by Avahi automatically, so there is nothing to set up on the clients.

> [!NOTE]
> In an Ubuntu virtual machine, set the network adapter to **Bridged** (in VMware: VM → Settings → Network Adapter → Bridged, with "Replicate physical network connection state").
> With the default NAT network, mDNS multicast does not reach the LAN, so no `.local` name resolves.
> After switching, restart the network and Avahi, then check the name:
>
> ```bash
> sudo systemctl restart NetworkManager avahi-daemon
> avahi-resolve -n home-management.local
> ```

## REST API

The API is used by the [HomeManagement.Client](../HomeManagement.Client) app.
All endpoints are under `/api`.
They need the `X-API-Key` header with the `Auth:Key` value (the key you sign in with), or the sign-in cookie.
The routes are in [ApiContracts.cs](../HomeManagement.Shared/Api/ApiContracts.cs), which the app also uses.

| Method | Route | Description |
|---|---|---|
| GET | `/api/dashboard` | Dashboard tiles |
| GET | `/api/devices` | Devices |
| POST | `/api/devices/{deviceId}/actions/{actionId}` | Runs a device action |
| GET | `/api/workflows` | Workflows |
| POST | `/api/workflows/{workflowId}/run` | Runs a workflow |
| PUT | `/api/workflows/{workflowId}/enabled` | Enables or disables a workflow |
| GET | `/api/cameras` | Cameras |
| GET | `/api/cameras/{camera}/snapshot?height=` | Camera snapshot |
| GET | `/api/cameras/{camera}/stream?height=&fps=` | MJPEG stream, proxied from Frigate |
