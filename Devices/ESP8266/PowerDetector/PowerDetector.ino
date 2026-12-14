#include <ESP8266WiFi.h>
#include <ArduinoJson.h>
#include <Preferences.h>
#include <H4.h>
#include "Config.h"
#include <WifiHelper.h>
#include <DeviceApi.h>

// The device is online while the grid has power, and reports the grid voltage measured with a ZMPT101B module:
// VCC to VIN (5 V), GND to GND, OUT to A0. A0 is the only analog input of the ESP8266, the D pins are digital only.
// The module outputs the mains waveform, scaled down by its potentiometer and centered at half of VCC.

#pragma region Configuration
const char* name = "power-detector";

const int analogPin = A0;

// 200 ms holds whole cycles at 50 Hz (10) and at 60 Hz (12), so a partial cycle does not skew the RMS.
// Timed in microseconds: a millisecond is 5% of a cycle, enough to move the RMS by tenths of a percent.
const unsigned long SAMPLING_WINDOW_US = 200000;
const unsigned long MEASUREMENT_INTERVAL_MS = 1000;
// The reported voltage is the average of the last measurements, 3 seconds with the interval above.
// A single measurement varies by about 1 V with the noise of the ADC, the average by about half of it.
const size_t AVERAGED_MEASUREMENTS = 3;
// The status is published when the voltage changes by this much, so it shows the voltage of the last seconds,
// and at the telemetry interval otherwise, which is also the heartbeat of the device.
const float PUBLISH_CHANGE = 2;
const uint32_t TELEMETRY_INTERVAL_MS = 10000;
// A measurement this far from the average is a real change, e.g. the power coming back or a surge, not noise.
// The average starts over from it, instead of drifting there over 3 seconds.
const float VOLTAGE_JUMP = 15;
// CALIBRATE and WAVEFORM average this many windows, so a single noisy window does not set the calibration.
const int COMMAND_WINDOWS = 5;

const int ADC_MAX = 1023;
const int ADC_RAIL_MARGIN = 4;   // A sample this close to 0 or ADC_MAX is at the end of the ADC range
// The waveform is cut off by the ADC when this share of the samples is at the end of its range. A share, not a single
// sample, because Wi-Fi transmissions throw single samples of the ESP8266 ADC far off.
// The peaks are not compared with each other: the grid waveform is distorted under load, so they differ anyway.
const float MAX_RAIL_SHARE = 0.01;
const float MIN_CALIBRATION_RMS = 20;  // ADC counts; a smaller signal is too coarse to calibrate on
const float MIN_VOLTAGE = 20;          // Below this the reading is noise of the module, not mains
const float MAX_CALIBRATION_FACTOR = 10;  // V per ADC count; more means the signal is far too small
#pragma endregion

#pragma region Globals
struct Measurement {
  float rms = 0;  // ADC counts
  int minimum = 0;
  int maximum = 0;
  bool isClipped = false;
};

Measurement latest;
float rmsHistory[AVERAGED_MEASUREMENTS];
size_t rmsCount = 0;
size_t nextRms = 0;
float voltsPerCount = 0;  // 0 until calibrated
float publishedVoltage = -1;  // -1 until a voltage is published

Preferences preferences;

const DeviceAction actions[] = {
  { "STATUS", "Get", "status" },
  { "CALIBRATE", "Post", "calibrate" },
  { "WAVEFORM", "Post", "waveform" }
};

H4 h4(9600);
MqttDevice device(name, actions, sizeof(actions) / sizeof(actions[0]));
#pragma endregion

void h4setup() {
  preferences.begin("voltage", true);  // readonly = true
  voltsPerCount = preferences.getFloat("factor", 0);
  preferences.end();
  if (!isCalibrated()) {
    Serial.printf("Not calibrated. Run CALIBRATE while the grid voltage is %.1f V.\n", calibrationVoltage);
  }

  connectToWifi(ssid, password);

  device.onCommand(handleCommand);
  device.addTelemetry("status", readStatus);
  device.setTelemetryInterval(TELEMETRY_INTERVAL_MS);
  device.enableOta(otaPassword);
  device.begin({ mqttHost, mqttPort, mqttUsername, mqttPassword });

  measure();
  h4.every(MEASUREMENT_INTERVAL_MS, measure);
}

bool isCalibrated() {
  return voltsPerCount > 0;
}

void measure() {
  bool wasClipped = latest.isClipped;
  latest = sampleWaveform();
  // A clipped waveform reads too low, so it would pull the average down.
  if (!latest.isClipped) {
    bool isJump = isCalibrated() && rmsCount > 0 && fabs(latest.rms - averageRms()) * voltsPerCount >= VOLTAGE_JUMP;
    if (isJump) {
      rmsCount = 0;
      nextRms = 0;
    }

    rmsHistory[nextRms] = latest.rms;
    nextRms = (nextRms + 1) % AVERAGED_MEASUREMENTS;
    rmsCount = std::min(rmsCount + 1, AVERAGED_MEASUREMENTS);
  }

  bool isChanged = isCalibrated() && !latest.isClipped && fabs(toVoltage(averageRms()) - publishedVoltage) >= PUBLISH_CHANGE;
  if (isChanged || latest.isClipped != wasClipped) {
    device.publishTelemetry("status");
  }

  Serial.printf("RMS: %.1f | Min: %d | Max: %d | Clipped: %s | Voltage: %.1f V\n",
                latest.rms,
                latest.minimum,
                latest.maximum,
                latest.isClipped ? "yes" : "no",
                toVoltage(averageRms()));
}

// The RMS of the waveform around its own mean, so the bias of the module, which drifts with its supply,
// does not need calibrating.
Measurement sampleWaveform() {
  Measurement result;
  result.minimum = ADC_MAX;
  int64_t sum = 0;
  int64_t sumOfSquares = 0;
  uint32_t count = 0;
  uint32_t railCount = 0;

  unsigned long start = micros();
  while (micros() - start < SAMPLING_WINDOW_US) {
    int sample = analogRead(analogPin);
    sum += sample;
    sumOfSquares += sample * sample;
    count++;
    if (sample <= ADC_RAIL_MARGIN || sample >= ADC_MAX - ADC_RAIL_MARGIN) {
      railCount++;
    }
    result.minimum = std::min(result.minimum, sample);
    result.maximum = std::max(result.maximum, sample);
  }

  float mean = (float)sum / count;
  float variance = (float)sumOfSquares / count - mean * mean;
  result.rms = sqrt(std::max(variance, 0.0f));
  result.isClipped = railCount > MAX_RAIL_SHARE * count;
  return result;
}

// The average of several windows, for commands that need one precise measurement now.
// The extremes are averaged too, so a sample thrown off by Wi-Fi in one window counts only a fifth.
Measurement sampleWaveformPrecisely() {
  float rmsSum = 0;
  long minimumSum = 0;
  long maximumSum = 0;
  Measurement result;
  for (int i = 0; i < COMMAND_WINDOWS; i++) {
    Measurement window = sampleWaveform();
    rmsSum += window.rms;
    minimumSum += window.minimum;
    maximumSum += window.maximum;
    result.isClipped = result.isClipped || window.isClipped;
    yield();  // Let Wi-Fi run between the windows
  }

  result.rms = rmsSum / COMMAND_WINDOWS;
  result.minimum = round((float)minimumSum / COMMAND_WINDOWS);
  result.maximum = round((float)maximumSum / COMMAND_WINDOWS);
  return result;
}

float averageRms() {
  if (rmsCount == 0) {
    return 0;
  }

  float sum = 0;
  for (size_t i = 0; i < rmsCount; i++) {
    sum += rmsHistory[i];
  }

  return sum / rmsCount;
}

float toVoltage(float rms) {
  float voltage = rms * voltsPerCount;
  return voltage < MIN_VOLTAGE ? 0 : voltage;
}

#pragma region Commands
CommandResult handleCommand(const String& command, const String&) {
  if (command == "calibrate") {
    return calibrate();
  }

  if (command == "waveform") {
    return describeWaveform();
  }

  return { false, "Unknown command '" + command + "'." };
}

// Measures the waveform now, to tell its shape remotely. The crest factor is the peak over the RMS: 1.41 for a pure
// sine, and lower when the op-amp of the module cuts the tops off, which makes the voltage nonlinear.
CommandResult describeWaveform() {
  Measurement measurement = sampleWaveformPrecisely();
  float peak = (measurement.maximum - measurement.minimum) / 2.0;
  String output = "RMS " + String(measurement.rms, 1)
                  + ", min " + String(measurement.minimum)
                  + ", max " + String(measurement.maximum)
                  + ", crest factor " + (measurement.rms > 0 ? String(peak / measurement.rms, 2) : String("n/a"));
  if (isCalibrated()) {
    output += ", " + String(toVoltage(measurement.rms), 1) + " V";
  }

  if (measurement.isClipped) {
    output += ", clipped";
  }

  return { true, output + "." };
}

// Takes the current grid voltage as calibrationVoltage from Config.h, so measure it with a multimeter first.
CommandResult calibrate() {
  Measurement measurement = sampleWaveformPrecisely();
  if (measurement.isClipped) {
    return { false, "The waveform is clipped (" + String(measurement.minimum) + " to " + String(measurement.maximum) + "), turn the potentiometer of the module down." };
  }

  if (measurement.rms < MIN_CALIBRATION_RMS) {
    return { false, "The signal is too small (RMS " + String(measurement.rms, 1) + "), check the wiring to A0 or turn the potentiometer of the module up." };
  }

  float factor = calibrationVoltage / measurement.rms;
  if (factor > MAX_CALIBRATION_FACTOR) {
    return { false, "The signal is too small for " + String(calibrationVoltage, 1) + " V, turn the potentiometer of the module up." };
  }

  preferences.begin("voltage", false);
  bool isStored = preferences.putFloat("factor", factor) > 0;
  preferences.end();
  if (!isStored) {
    return { false, "Failed to store the calibration." };
  }

  voltsPerCount = factor;
  // Start the average over, so it does not mix readings of the old potentiometer position.
  latest = measurement;
  rmsHistory[0] = measurement.rms;
  rmsCount = 1;
  nextRms = 1;
  device.publishTelemetry("status");

  return { true, "Calibrated to " + String(calibrationVoltage, 1) + " V at RMS " + String(measurement.rms, 1) + "." };
}
#pragma endregion

#pragma region Telemetry
String readStatus() {
  JsonDocument doc;
  if (!isCalibrated()) {
    doc["error"] = "Uncalibrated";
    doc["detail"] = "Measure the grid voltage with a multimeter, set calibrationVoltage in Config.h to it and run CALIBRATE.";
  } else if (latest.isClipped) {
    doc["error"] = "Clipped";
    doc["detail"] = "The waveform is cut off, turn the potentiometer of the module down and run CALIBRATE again.";
  } else {
    publishedVoltage = toVoltage(averageRms());
    doc["voltage"] = serialized(String(publishedVoltage, 1));
  }

  String out;
  serializeJson(doc, out);
  return out;
}
#pragma endregion
