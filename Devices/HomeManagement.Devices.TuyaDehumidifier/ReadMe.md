# HomeManagement.Devices.TuyaDehumidifier

A .NET device agent for a Tuya dehumidifier, e.g. the Meaco Arete Two 12L controlled by the Smart Life app.
It connects to the MQTT broker through `HomeManagement.DeviceSdk` and controls the dehumidifier on the local network with the Tuya local protocol of [`HomeManagement.Devices.Tuya`](../HomeManagement.Devices.Tuya/ReadMe.md), without the Tuya cloud.
It has no HTTP endpoints.

| Action | Type | Key | Parameter | Value |
| --- | --- | --- | --- | --- |
| POWER | Post | `power` | Toggle: `on` or `off` | the new status |
| HUMIDITY | Post | `target` | Number: 35 to 70 in steps of 5, in % | the new status |
| MODE | Post | `mode` | Choice: `smartHumidity`, `laundry`, `night` or `airPurifier` | the new status |
| STATUS | Get | `status` | | see below |

Each Post action takes its value in the command payload, e.g. `{"value":"50"}`, so the hub shows one control per action instead of a button per value.
Each parameter reads its current value from STATUS (`$.status`, `$.targetHumidity` and `$.mode`), so the controls show what the dehumidifier does.
The hub moves workflow steps and dashboard widgets of the former actions with one key per value, e.g. `target/50` or `power/on`, to these actions with that value.
Only `mode/laundry` of the former mode keys matches a MODE value; steps that used another mode keep their former action and need the MODE value chosen again.

STATUS is JSON:

```json
{"status":"on","mode":"smartHumidity","humidity":72,"targetHumidity":55,"tankFull":false,"defrosting":false,"faults":""}
```

- `mode`: `smartHumidity`, `laundry`, `night` or `airPurifier`; a mode of another model shows as the dehumidifier reports it.
- `humidity`: humidity of the room, in %; left out in night mode, see below.
- `targetHumidity`: humidity the dehumidifier keeps, from 35% to 70% in steps of 5.
- `tankFull`: the water tank is full and the dehumidifier stopped.
- `defrosting`: the coil is defrosting.
- `faults`: other fault codes of the dehumidifier, e.g. `E1, L2`, empty when there are none.

The dehumidifier pushes every change, so STATUS is published as soon as it changes, also when its buttons are pressed or the Smart Life app changes it.
It is also published every `TelemetryIntervalSeconds` (300 by default).

The Wi-Fi module of the dehumidifier accepts every command, whether or not the dehumidifier acts on it, so a Post action waits for the dehumidifier to report the new value, for up to 5 seconds.
Then it returns the new status; otherwise the command fails with the reason, e.g. that the dehumidifier is off, when it ignores a new mode.

In night mode the dehumidifier stays connected, but it neither acts on commands nor reports its data points, until night mode is turned off with its buttons.
The commands fail then, and STATUS leaves out `humidity`: the Wi-Fi module has the 50% it starts with, or the reading from before night mode, not a current one.

Workflows can use the STATUS properties, e.g. notify when `$.tankFull` is `true`, or set POWER to on when `$.humidity` of a humidity sensor is above 65.

The device is online while the agent is connected to the dehumidifier, not while this agent runs.
A dehumidifier that loses power shows as offline within 30 seconds, and as online again as soon as it is back.
While it is offline, STATUS keeps the last value it had.

Data points of the Arete Two: `1` power, `2` target humidity, `4` mode, `16` humidity and `19` faults.

## Settings

Copy `appsettings.json` to `appsettings.Development.json` and add the [Tuya settings](../HomeManagement.Devices.Tuya/ReadMe.md#settings) of the dehumidifier.
It is in `.gitignore`, so it is never committed, and `deploy.ps1` deploys it as `appsettings.json`:

```json
"Tuya": {
  "Host": "192.168.50.10",
  "DeviceId": "<Device ID>",
  "LocalKey": "<local key>",
  "Version": "3.5"
}
```

- `DeviceName`, `DeviceId` and `TelemetryIntervalSeconds`: the device on the broker.

## Deploy

Run from this folder:

```powershell
.\deploy.ps1
```

The default target is the hub, `vladislav@home-management.local`, which also runs the broker at `mqtt://localhost:1883`.
The script publishes the project, replaces the published `appsettings.json` with `appsettings.Development.json` and copies it to `~/Projects/HomeManagement.Devices.TuyaDehumidifier.new`.
`install.sh` makes the settings readable only by the user, swaps the folders and writes the `home-management-tuya-dehumidifier` systemd unit.

```bash
systemctl status home-management-tuya-dehumidifier
sudo systemctl restart home-management-tuya-dehumidifier
journalctl -u home-management-tuya-dehumidifier -f
```
