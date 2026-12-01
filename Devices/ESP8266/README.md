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
