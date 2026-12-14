# ESP32

## BluettiBridge

Reads a Bluetti AP300 over Bluetooth LE and connects it to HomeManagement as the `Bluetti` device.
Other Bluetti models are not supported.
The ESP32 is the device: it publishes the power station's status as telemetry and switches its outputs, following [DeviceProtocol.md](../../HomeManagement/DeviceProtocol.md).

| Action | Type | Command | Value |
|---|---|---|---|
| STATUS | Get | `status` | |
| POLLING | Post | `polling` | `on` or `off`, shown from `polling` in the status |
| AC | Post | `ac` | `on` or `off`, shown from `acOutput` in the status |

POLLING and AC are switches: one action each with an `on` or `off` value, see Action parameters in DeviceProtocol.md.
When the new firmware connects, the hub moves the workflow steps and widgets of the former POLLING ON, POLLING OFF, AC ON and AC OFF actions to them.

AC switches the inverter, which powers the 230 V outputs, like the power button on the power station.
`acOutput` in the status shows its state.
The DC switch (`dc`) is commented out in the sketch, because nothing is connected to the DC outputs.
The inverter draws some power even without a load, so turning AC off while nothing needs it makes the battery last longer.

The status is JSON, for example:

```json
{
  "polling": true,
  "connected": true,
  "model": "AP300",
  "serialNumber": "2340000123456",
  "batteryPercent": 87,
  "acInputPower": 146,
  "acInputVoltage": 231.4,
  "acInputCurrent": 0.8,
  "dcInputPower": 412,
  "acOutputPower": 96,
  "dcOutputPower": 12,
  "acOutputVoltage": 230.1,
  "timeRemainingSeconds": 11520,
  "charging": true,
  "solar1": { "power": 262, "voltage": 38.2, "current": 6.8 },
  "solar2": { "power": 150, "voltage": 36.9, "current": 4.0 },
  "acOutput": "on",
  "dcOutput": "off",
  "acEco": { "state": "off" },
  "dcEco": { "state": "off" },
  "chargingMode": "standard",
  "powerLifting": "off",
  "batteryRangeStart": 20,
  "batteryRangeEnd": 82
}
```

Values not read yet are left out, and `error` explains why the power station is not connected.
`timeRemainingSeconds` is whole seconds, which the hub shows as a duration such as `3 h 12 min`, and, as in the Bluetti app, it is the time until the battery is full while it charges and until it is empty while it discharges.
`charging` tells which: it is true when the input power is higher than the output power.
The ECO mode turns an output off after it stays below a minimum power for a few hours, and `chargingMode` is `standard`, `silent`, `turbo` or `custom`.
`batteryRangeStart` and `batteryRangeEnd` are the battery range set in the Bluetti app: the power station stops discharging at the start and stops charging at the end, in percent, which keeps a reserve for outages and spares the battery.
The sketch also reads the BMS version, the Wi-Fi name of the power station, the ECO hours and minimum powers and the display timeout, but their lines in the status are commented out.
The power station is polled every 10 seconds, and the status is published as soon as it changes and every minute.

Turning POLLING off disconnects from the power station, for example at night when no updates are needed, and frees it for the Bluetti app.
The status then shows `"polling": false` with the model and serial number, but without readings, which would be stale.
Turning it on connects again, and the setting is kept across restarts of the ESP32.
After a disconnect, including turning POLLING off and restarting or uploading to the ESP32 while it is connected, the AP300 refuses new connections for about 2 minutes.
The ESP32 keeps retrying, so the readings come back by themselves after that.

### Protocol

The sketch uses the Modbus protocol of the Bluetti app, ported from [bluetti_mqtt](https://github.com/warhammerkid/bluetti_mqtt) and [bluetti-bt-lib](https://github.com/Patrick762/bluetti-bt-lib).
The AP300 registers come from the [ap300-el100v2-registers](https://github.com/sidieje/bluetti-bt-lib/tree/ap300-el100v2-registers) branch of bluetti-bt-lib.

- After connecting, the ESP32 checks the model and reads the serial number (110 to 119), the BMS version (6175) and the Wi-Fi name (12002).
- Every poll reads the battery (102), the time until full or empty in minutes (104) and the DC output, AC output, DC input and AC input powers (140 to 146).
- It also reads both solar inputs (1212 to 1222), the AC input voltage and current (1314, 1315), the AC output frequency and voltage (1500, 1511), the output states and settings (2011 to 2023) and the display timeout (2067).
- Outputs are switched with registers 2011 (AC) and 2012 (DC).

Newer Bluetti firmware (IoT module 9046 and later) encrypts the connection.
The power station then sends a challenge right after the connection, and the ESP32 answers it with the key exchange of the Bluetti app: an AES-128 key from the challenge, signed P-256 public keys, and an AES-256 key from ECDH for the Modbus frames ([BluettiEncryption.cpp](BluettiBridge/BluettiEncryption.cpp)).
Older firmware sends no challenge, and the ESP32 talks to it without encryption.

The power station accepts only one Bluetooth connection, so close the Bluetti app while the ESP32 is connected.

### Setup

1. Install the ESP32 boards (`esp32` by Espressif, 3.x) in the Arduino IDE.
2. Install the libraries listed in the [ESP8266 README](../ESP8266/README.md): H4, H4Tools, H4AsyncTCP, H4AsyncMQTT, ArduinoJson, `DeviceApi` and `WifiHelper`.
   `DeviceApi` and `WifiHelper` support both the ESP8266 and the ESP32.
3. Copy `BluettiBridge/Config.h.example` to `BluettiBridge/Config.h` and fill in Wi-Fi, the broker, and optionally the Bluetooth address of the power station.
4. Select the board, e.g. `ESP32C6 Dev Module` with `Flash Size: 16MB` and `Partition Scheme: 16M Flash (3MB APP/9.9MB FATFS)` and `USB CDC On Boot: Enabled` so the log reaches the Serial Monitor over USB, or `ESP32 Dev Module` with `Minimal SPIFFS (1.9MB APP with OTA/190KB SPIFFS)`, because Wi-Fi and Bluetooth (about 1.7 MB) do not fit the default 1.2 MB app partition.
   Both schemes have two app partitions, which uploads over Wi-Fi need; a `No OTA` scheme cannot take them.
5. Upload over USB, and the `Bluetti` device appears on the Devices page.
   With `otaPassword` set in `Config.h`, later uploads can go over Wi-Fi, see [Uploading over Wi-Fi](../ESP8266/README.md#uploading-over-wi-fi-ota).
   An upload over Wi-Fi also disconnects from the power station, so the readings are back about 2 minutes after the restart.
