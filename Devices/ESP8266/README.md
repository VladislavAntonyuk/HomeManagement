# ESP8266

Arduino sketches for ESP8266 boards that connect to HomeManagement as devices.

## Board setup

Install the ESP8266 board in the Arduino IDE: [how to install the ESP8266 board](https://randomnerdtutorials.com/how-to-install-esp8266-board-arduino-ide/).

## Wiring a relay

### ESP8266 to relay

| ESP8266 pin | Relay pin |
|---|---|
| A digital pin, for example D1 | IN |
| GND | GND |
| 3.3V | VCC (V+) |

### Relay to a socket

1. Connect one wire of the socket to COM on the relay.
2. Connect the other wire to NO (normally open) or NC (normally closed), depending on how you want to control the socket.
3. Close the circuit by connecting the wire from NO or NC to the power.

> [!WARNING]
> Mains voltage is dangerous.
> Turn off the power before wiring.

## Connecting to HomeManagement

The sketches connect to the MQTT broker of HomeManagement with MQTT v5 and follow the device protocol in [DeviceProtocol.md](../../HomeManagement/DeviceProtocol.md).
The shared code is in the `DeviceApi` library (`MqttDevice`), which every sketch uses directly.
There is no HTTP server on the devices.
The only port a device opens is the ArduinoOTA port for firmware uploads from your computer, see [Uploading over Wi-Fi](#uploading-over-wi-fi-ota); the hub never uses it.
Each device registers itself on the Devices page as soon as it connects.

### Libraries

Install them in the Arduino sketchbook (`Documents/Arduino/libraries`):

| Library | Version | Source |
|---|---|---|
| [H4](https://github.com/hamzahajeir/H4) | 4.0.10, commit 9125640 | GitHub |
| [H4Tools](https://github.com/hamzahajeir/H4Tools) | 0.0.16, commit 396d0c5 | GitHub |
| [H4AsyncTCP](https://github.com/hamzahajeir/H4AsyncTCP) | 0.0.25, commit 90ec706 | GitHub |
| [H4AsyncMQTT](https://github.com/hamzahajeir/H4AsyncMQTT) | 1.0.0-rc12, commit 6fbf4cb | GitHub |
| ArduinoJson | latest | Library Manager |
| [Preferences](https://github.com/vshymanskyy/Preferences) by Volodymyr Shymanskyy | 2.4.0 | Library Manager |
| `DeviceApi` and `WifiHelper` | | [`libraries`](libraries) in this folder, for example as junctions |

`Preferences` is used by `CODetector` and `Motor` to keep settings in flash.
`DeviceApi` and `WifiHelper` also build for the ESP32, see the [ESP32 README](../ESP32/README.md).

### Writing a sketch

The H4 scheduler owns `setup()` and `loop()`, so the sketches use `h4setup()` and H4 timers (`h4.every`, `h4.once`).

### Configuration

Copy `Config.h.example` to `Config.h` in the sketch folder and fill in the Wi-Fi and broker settings.
The ESP8266 cannot resolve `.local` names, so `mqttHost` is the IP address of the hub.
Set `otaPassword` to enable uploads over Wi-Fi.

### Uploading over Wi-Fi (OTA)

Every sketch calls `device.enableOta(otaPassword)`, so after the first upload over USB the device accepts new firmware over Wi-Fi with [ArduinoOTA](https://arduino-esp8266.readthedocs.io/en/latest/ota_updates/readme.html#arduino-ide).
The device announces itself over mDNS with its device id, e.g. `second-floor-door-lamp`, and only accepts an upload with the right `otaPassword`.
OTA is off when `otaPassword` is empty.

In the Arduino IDE, pick the device under **Tools › Port › Network ports**, upload as usual, and enter the password when asked.
Your computer must be in the same network as the device, and the firewall must allow the Arduino IDE, because the device connects back to it to download the firmware.

The network ports of the Arduino IDE and arduino-cli are found with mDNS, which often misses ESP8266 devices.
[`ota-upload.ps1`](../ota-upload.ps1) does not need it: it compiles the sketch and sends it straight to the device, with the password from the sketch's `Config.h`.
Every device has a `deploy.ps1` in its sketch folder that calls it with the device id, the board and the build options:

```powershell
.\ESP8266\CODetector\deploy.ps1 -Address 192.168.50.98
```

The address is the IP address the device shows on the Devices page; without `-Address`, the script asks for it.

| Device | Script | Device id |
|---|---|---|
| CO detector | `CODetector\deploy.ps1` | `codetector` |
| Indoor temperature and humidity | `TemperatureAndHumidity\deploy-indoor.ps1` | `indoor-temperature-and-humidity` |
| Outdoor temperature and humidity | `TemperatureAndHumidity\deploy-outdoor.ps1` | `outdoor-temperature-and-humidity` |
| Grid power detector | `PowerDetector\deploy.ps1` | `power-detector` |
| Second floor door lamp | `WifiLamp\deploy.ps1` | `second-floor-door-lamp` |
| Chicken door | `Motor\deploy.ps1` | `chickendoor` |
| Soil moisture | `SoilMoistureSensor\deploy.ps1` | `soilmoisturesensor` |
| Well water level | `WellWaterLevel\deploy.ps1` | `wellwaterlevel` |
| Water pump | `WaterPump\deploy.ps1` | `waterpump` |
| Bluetti bridge (ESP32-C6) | `..\ESP32\BluettiBridge\deploy.ps1` | `bluetti` |

The ESP8266 devices are built for a NodeMCU 1.0 (ESP-12E), which also runs on other ESP-12 boards with 4 MB of flash such as the D1 mini.
The indoor and outdoor sensors share the `TemperatureAndHumidity` sketch, so each needs its own name and MQTT client id: `deploy-indoor.ps1` defines `INDOOR` and `deploy-outdoor.ps1` defines `OUTDOOR`.
The sketch does not compile without one of them, so the two sensors can never connect with the same client id.
For an upload over USB from the Arduino IDE, add `#define INDOOR` or `#define OUTDOOR` at the top of the sketch, and remove it afterwards.
On the first upload, Windows asks whether `python3.exe` may accept connections: allow it for private networks, otherwise the upload fails with error 2 (connect error) on the device.
The upload takes from 30 seconds to a few minutes, depending on the Wi-Fi signal.

When an upload starts, the device runs its power-off handler, e.g. switches the pump or the motor off, and reports `offline`.
After the upload it restarts with the new firmware and connects again; when the upload fails, it reports `online` again and keeps running the old firmware.
OTA needs flash for two copies of the firmware: a sketch is about 400 KB, so use a board with at least 2 MB of flash, such as a D1 mini or a NodeMCU with 4 MB.
On an ESP32, use a partition scheme with OTA, see the [ESP32 README](../ESP32/README.md).

## Sketches

### WellWaterLevel

Measures the water level of a well with a waterproof ultrasonic sensor (JSN-SR04T or AJ-SR04M) on D2 (trigger) and D1 (echo), mounted at the top of the well and pointing down.

| Action | Type | Command |
|---|---|---|
| STATUS | Get | `status` |

Each reading is the median of 7 pings, and it needs at least 4 plausible echoes.
Set the well geometry in `Config.h`:

| Setting | Meaning |
|---|---|
| `sensorToBottomCm` | Distance from the sensor down to the bottom of the well, in cm. |
| `wellDiameterCm` | Inner diameter of the round well, in cm, used for the liters. |
| `minLevelCm` | Water level above the bottom that counts as empty, e.g. the pump intake. `0` uses the bottom. |

```json
{ "distanceToWaterCm": 312.4, "levelCm": 187.6, "levelPercent": 39, "liters": 1473, "belowMinLevel": false }
```

`levelCm` is the water column above the bottom, and `liters` is its volume.
`levelPercent` is 0 at `minLevelCm` and 100 when the water reaches the closest distance the sensor can measure (20 cm).
When the echo is not stable, the status has an `error` instead of the readings, so a workflow can use the JSON path `$.error`:

```json
{ "error": "NoStableEcho", "detail": "Failed to get a stable ultrasonic echo from the water surface. Check for condensation or wall interference.", "validSamples": 2 }
```

### SoilMoistureSensor

Reads a capacitive soil moisture sensor on A0.

| Action | Type | Command |
|---|---|---|
| STATUS | Get | `status` |

```json
{ "moisture": 42, "state": "OPTIMAL", "adc": 574, "voltage": 1.85 }
```

`moisture` is a percentage from 0 to 100, so a workflow can use `$.moisture < 20`.
`state` is `DRY` below `dryBelowPercent`, `WET` above `wetAbovePercent`, and `OPTIMAL` in between.
Calibrate the sensor in `Config.h`: `adcDry` is the raw reading in dry air and `adcWet` the raw reading in water.

### PowerDetector

Is online while the grid has power, and measures the grid voltage with a ZMPT101B voltage transformer module.
Wire VCC to VIN (5 V from USB), GND to GND and OUT to A0.
A0 is the only analog input of the ESP8266, so the voltage cannot be read on a D pin.
The NodeMCU divides A0 down to the 1 V of the ADC, so it reads 0 to about 3.2 V.
Do not power the module from 3V3: its op-amp then saturates at about 2 V, close above its midpoint of 1.65 V, and squeezes the waveform long before cutting it off, so the voltage reads too high below the calibration point and too low above it.
On 5 V the midpoint is about 800 on A0 and the waveform has room up to the end of the range of the ADC, which the sketch reports as `Clipped`.

> Turn off the power before wiring the mains side of the module.

| Action | Type | Command |
|---|---|---|
| STATUS | Get | `status` |
| CALIBRATE | Post | `calibrate` |
| WAVEFORM | Post | `waveform` |

```json
{ "voltage": 229.4 }
```

Every second the device samples the waveform for 200 ms, whole cycles at both 50 Hz and 60 Hz, and computes its RMS.
`voltage` is the average of the last 3 measurements, so 3 seconds, and `0` below 20 V.
The status is published when the voltage changes by 2 V or more, and every 10 seconds otherwise.
A measurement 15 V or more off the average, e.g. when the power comes back or surges, starts the average over.
WAVEFORM measures the waveform over 5 windows, a second, and returns it in the command response, so its shape can be checked without the serial log, e.g. `RMS 48.1, min 738, max 882, crest factor 1.50, 228.1 V.`
The crest factor is the peak over the RMS: 1.41 for a pure sine, a bit more with the noise of the USB supply, and lower when the waveform is cut off.
CALIBRATE averages the same 5 windows.

Set up the module once it is wired:

1. Turn the potentiometer until WAVEFORM shows an RMS of about 50 at 230 V.
   That leaves room up to about 280 V at the top of the range of A0 and still measures 150 V well.
   `min` and `max` that stay the same in every run and a crest factor below 1.35 mean the tops are cut off.
2. Run CALIBRATE while the voltage is `calibrationVoltage` from `Config.h`.
   An inverter, e.g. a power station, holds its voltage steadier than the grid; measure it with a multimeter.
   The device stores the scale in flash, so it survives restarts and uploads.
3. If the grid still reads off, fine-tune against a multimeter on the grid: turn the potentiometer by a quarter turn at a time, and compare WAVEFORM with the multimeter read at the same moment, until they match.
   This needs no stable voltage, unlike CALIBRATE.
   Do not run CALIBRATE afterwards, it would undo the fine-tuning.

Until calibrated, or while the waveform is cut off, the status has an `error` instead of the voltage, with the code `Uncalibrated` or `Clipped`:

```json
{ "error": "Clipped", "detail": "The waveform is cut off, turn the potentiometer of the module down and run CALIBRATE again." }
```

### WaterPump

Switches a water pump with a relay on `pumpPin`.

| Action | Type | Command |
|---|---|---|
| ON | Post | `pump/on` |
| OFF | Post | `pump/off` |
| STATUS | Get | `status` |

```json
{ "running": false, "runSeconds": 600, "maxRunSeconds": 600, "stopReason": "timeout" }
```

The pump protects itself, so it cannot run dry for long when the hub or the network fails:

- It stops by itself after `maxRunSeconds`, with the stop reason `timeout`.
  Another ON while it runs does not restart the timer.
- It stops when the device loses Wi-Fi or the MQTT connection, with the stop reason `disconnect`.
- It is off after a restart, with the stop reason `boot`, and RESTART or SHUTDOWN stop it with `shutdown`.

OFF stops it with the stop reason `manual`.
`runSeconds` is the time of the current run while the pump runs, and of the last run while it is stopped.
`stopReason` is `null` while the pump runs.
Set `relayActiveLow` to `false` for a relay module that switches on when the pin is HIGH.
