# HomeManagement.Devices.TuyaPlug

A .NET device agent for a Tuya smart plug, e.g. the MOES 16A Wi-Fi plug with power monitoring.
It connects to the MQTT broker through `HomeManagement.DeviceSdk` and controls the plug on the local network with the Tuya local protocol of [`HomeManagement.Devices.Tuya`](../HomeManagement.Devices.Tuya/ReadMe.md), without the Tuya cloud.
It has no HTTP endpoints.

| Action | Type | Key | Value |
| --- | --- | --- | --- |
| ON | Post | `power/on` | `{"status":"on"}` |
| OFF | Post | `power/off` | `{"status":"off"}` |
| STATUS | Get | `power` | `{"status":"on"}` or `{"status":"off"}` |

The plug pushes every change, so STATUS is published as soon as the outlet switches, also with its button or in the Tuya app.
It is also published every `TelemetryIntervalSeconds` (120 by default).
ON and OFF wait for the plug to report the new state, for up to 5 seconds, and fail when it does not.

The device is online while the agent is connected to the plug, not while this agent runs.
A plug that loses power shows as offline within 30 seconds, and as online again as soon as it is back.
While it is offline, STATUS keeps the last value it had.

## Settings

Copy `appsettings.json` to `appsettings.Development.json` and add the [Tuya settings](../HomeManagement.Devices.Tuya/ReadMe.md#settings) of the plug.
It is in `.gitignore`, so it is never committed, and `deploy.ps1` deploys it as `appsettings.json`:

```json
"Tuya": {
  "Host": "192.168.50.20",
  "DeviceId": "<Device ID>",
  "LocalKey": "<local key>",
  "Version": "3.5",
  "SwitchDataPoint": 1
}
```

- `Tuya:SwitchDataPoint`: number of the data point that switches the outlet, `1` (`switch_1` in the cloud) on single-outlet plugs.
  When it is wrong, the agent logs the data points the plug has.
- `DeviceName`, `DeviceId` and `TelemetryIntervalSeconds`: the device on the broker.
  Run one instance per plug, each with its own `DeviceId`.

## Deploy

Run from this folder:

```powershell
.\deploy.ps1
```

The default target is the hub, `vladislav@home-management.local`, which also runs the broker at `mqtt://localhost:1883`.
The script publishes the project, replaces the published `appsettings.json` with `appsettings.Development.json` and copies it to `~/Projects/HomeManagement.Devices.TuyaPlug.new`.
`install.sh` makes the settings readable only by the user, swaps the folders and writes the `home-management-tuya-plug` systemd unit.

```bash
systemctl status home-management-tuya-plug
sudo systemctl restart home-management-tuya-plug
journalctl -u home-management-tuya-plug -f
```
