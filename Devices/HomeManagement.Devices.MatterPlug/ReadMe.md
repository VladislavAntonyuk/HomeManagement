# HomeManagement.Devices.MatterPlug

A .NET device agent for a Matter smart plug, e.g. the MOES MWP-EU16M that switches the boiler.
It connects to the MQTT broker through `HomeManagement.DeviceSdk` and controls the plug on the local network, without a cloud.
It has no HTTP endpoints.

| Action | Type | Key | Value |
| --- | --- | --- | --- |
| ON | Post | `power/on` | `{"status":"on"}` |
| OFF | Post | `power/off` | `{"status":"off"}` |
| STATUS | Get | `power` | the switch and the readings, see below |

```json
{ "status": "on", "power": 1950.4, "current": 7.71, "voltage": 253.1, "energy": 9.265 }
```

- `power` in W, `current` in A and `voltage` in V, now.
- `energy` in kWh, in total since the meter of the plug was last reset.
  Plugs do not push it, so the agent reads it every minute.

Readings the plug does not have are left out.

The plug pushes every change, so STATUS is published as soon as the outlet switches, also with its button or in another app, and when the power changes by 10% and at least 10 W, or the current by 10% and at least 0.05 A, e.g. when the boiler starts or stops heating.
The plug reports the current a moment after the power, so the first of these messages can still have the old current; the next one corrects it.
It is also published every `TelemetryIntervalSeconds` (120 by default).
ON and OFF wait for the plug to report the new state, for up to 5 seconds, and fail when it does not.

The device info has the Wi-Fi signal, the uptime and the restart count of the plug.
Plugs do not push these, so the agent reads them every minute.

The device is online while the Matter server reaches the plug, not while this agent runs.
While it is offline, STATUS keeps the last value it had.

## Matter server

The agent does not speak Matter itself.
It uses the WebSocket API of [matterjs-server](https://github.com/matter-js/matterjs-server), which pairs with the devices and keeps the connection to them.
The server runs on the hub as the `matter-server` service of [tools/docker-compose.yml](../../tools/docker-compose.yml), and only accepts connections from the hub itself.

Its data is in `~/Projects/matter-server` and holds the keys of the paired devices.
Without them every device must be paired again, so back the folder up, and never run two servers with the same keys.
The container runs as user 1000, which must own the folder.

The server needs IPv6 on the network interface of the LAN, also when the devices have IPv4 addresses.
Without it, it does not find any device.

## Pair a plug

A plug that is already in Apple Home, Google Home or Smart Life stays there: Matter devices can belong to several apps.

1. In that app, turn on the pairing mode of the plug, which shows a new code for a few minutes.
   The code printed on the plug only works while it is not paired.
2. Open a tunnel to the dashboard of the server, and then `http://localhost:5580` in a browser:

   ```powershell
   ssh -L 5580:127.0.0.1:5580 vladislav@home-management.local
   ```

3. Commission the plug as an existing device on the network, with the code.
4. Set `Matter:NodeId` to the number the server gave it.

## Settings

They are in `appsettings.json`, which has no secrets:

```json
"Matter": {
  "ServerUrl": "ws://localhost:5580/ws",
  "NodeId": 3,
  "Endpoint": 1
}
```

- `Matter:ServerUrl`: address of the Matter server.
- `Matter:NodeId`: number of the plug on the Matter server.
  When the server has no such device, the agent logs the numbers it has.
- `Matter:Endpoint`: the endpoint that switches the outlet, `1` on single-outlet plugs.
- `DeviceName`, `DeviceId` and `TelemetryIntervalSeconds`: the device on the broker.
  Run one instance per plug, each with its own `DeviceId`.

## Deploy

Start the `matter-server` service first, then run from this folder:

```powershell
.\deploy.ps1
```

The default target is the hub, `vladislav@home-management.local`, which also runs the broker at `mqtt://localhost:1883`.
The script publishes the project and copies it to `~/Projects/HomeManagement.Devices.MatterPlug.new`.
`install.sh` swaps the folders and writes the `home-management-matter-plug` systemd unit.
It also removes the service of the Tuya plug agent that this one replaced.

```bash
systemctl status home-management-matter-plug
sudo systemctl restart home-management-matter-plug
journalctl -u home-management-matter-plug -f
docker logs -f matter-server
```
