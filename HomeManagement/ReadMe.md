# HomeManagement

The hub: the web UI, the REST API for the [HomeManagement.Client](../HomeManagement.Client) app and the MCP server.
It talks to devices only through the MQTT broker.
The device protocol is in [DeviceProtocol.md](DeviceProtocol.md).

It runs on an Orange Pi as the `home-management` systemd service and is reachable at `http://home-management.local`.
The IP camera UI (Frigate) is served through the hub at `http://home-management.local:8080`, see [Cameras](#cameras).

## Deploy

Run from this folder:

```powershell
.\deploy.ps1
```

The script:

1. Publishes the hub for `linux-arm64`.
2. Replaces the published `appsettings.json` with `appsettings.Development.json`, which holds the hub's secrets and is not committed.
3. Copies the output to `~/Projects/HomeManagement.new` on the hub, `vladislav@home-management.local` by default; another one is `.\deploy.ps1 -Target user@host`.
4. Runs `install.sh` there, which writes the `home-management` systemd unit for the user it runs as, swaps the folders and starts the service.

The first deploy on a new system creates the service, so there is nothing to set up by hand.
The hub needs .NET in `~/.dotnet` or on the `PATH`.
The database is in `~/.local/share/HomeManagement/home_management.db`, so it is kept between deploys.

The service runs as the deploying user and listens on port 80 with `CAP_NET_BIND_SERVICE`, not as root:

```bash
systemctl status home-management
journalctl -u home-management -f
```

`install.sh` also adds the polkit rule `/etc/polkit-1/rules.d/50-home-management.rules`, which lets that user reboot and shut down the hub without a password.
The Reboot and Shut down buttons on the Home page need it.

To run the hub by hand instead, after stopping the service:

```bash
cd ~/Projects/HomeManagement
~/.dotnet/dotnet HomeManagement.dll --urls http://+:5000
```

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

The History page shows the numeric readings of a device over the last day, week, month or 6 months.
Next to the average, every chart has a line of the highest and of the lowest single readings, so short peaks and drops stay visible.
A gap means the device sent nothing, e.g. because it was offline.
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

The Frigate UI is on port 8080 of every address the hub UI answers on, e.g. `http://home-management.local:8080` or `http://192.168.50.151:8080`.
The IP address also works away from home, through the Tailscale subnet route.
The hub listens on 8080 (see [install.sh](install.sh)), and the `UiHostsPort` metadata of the Frigate route in `appsettings.json` adds `<UI host>:8080` for the main host and each of `UiHosts`, see [UiHostsPortConfigFilter.cs](Infrastructure/Extensions/UiHostsPortConfigFilter.cs).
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
