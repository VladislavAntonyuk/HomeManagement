# HomeManagement.Devices.TuyaDehumidifier

A .NET device agent for a Tuya dehumidifier, e.g. the Meaco Arete Two 12L controlled by the Smart Life app.
It connects to the MQTT broker through `HomeManagement.DeviceSdk` and controls the dehumidifier through the Tuya Cloud OpenAPI, with the client in `HomeManagement.Devices.Tuya`.
It has no HTTP endpoints.

| Action | Type | Key | Value |
| --- | --- | --- | --- |
| ON | Post | `power/on` | the new status, or `{"status":"on"}` before the first read |
| OFF | Post | `power/off` | the new status, or `{"status":"off"}` before the first read |
| HUMIDITY 35% ... HUMIDITY 70% | Post | `target/35` ... `target/70` | the new status, or `{"targetHumidity":50}` before the first read |
| STATUS | Get | `status` | see below |

STATUS is JSON:

```json
{"status":"on","humidity":72,"targetHumidity":55,"tankFull":false,"defrosting":false,"faults":""}
```

- `humidity`: humidity of the room, in %.
- `targetHumidity`: humidity the dehumidifier keeps, from 35% to 70% in steps of 5.
- `tankFull`: the water tank is full and the dehumidifier stopped.
- `defrosting`: the coil is defrosting.
- `faults`: other fault codes of the dehumidifier, e.g. `E1, L2`, empty when there are none.

STATUS is read every `TelemetryIntervalSeconds` (300 by default).
The Post actions publish the new status right away, once a STATUS was read.
Changes made with the buttons of the dehumidifier or in the Smart Life app show up at the next read.

Workflows can use the STATUS properties, e.g. notify when `$.tankFull` is `true`, or run ON when `$.humidity` of a humidity sensor is above 65.

The device is online while the dehumidifier is connected to the Tuya cloud, not while this agent runs.
Each read also checks that connection, so a dehumidifier that loses power shows as offline within one interval, and as online again at the first read after it reconnects.
While it is offline, STATUS keeps the last value it had.

## Tuya Cloud project

The dehumidifier uses the same Tuya Cloud project as the [Tuya plug](../HomeManagement.Devices.TuyaPlug/ReadMe.md#tuya-cloud-project), with the same Access ID and Access Secret.
Once the Smart Life account is linked to the project, every device of the account is in its device list, so a new device needs no change on the platform.
Its **Device ID** is on the **Devices** tab of the project.

Every read is one API call of the IoT Core quota, shared with the plug, so keep `TelemetryIntervalSeconds` high enough for it.

## Settings

Copy `appsettings.json` to `appsettings.Development.json` and add the Tuya keys.
It is in `.gitignore`, so it is never committed, and `deploy.ps1` deploys it as `appsettings.json`:

```json
"Tuya": {
  "BaseUrl": "https://openapi.tuyaeu.com",
  "AccessId": "<Access ID>",
  "AccessSecret": "<Access Secret>",
  "DeviceId": "<Device ID>"
}
```

- `Tuya:BaseUrl`: OpenAPI endpoint of the data center, as for the plug.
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
