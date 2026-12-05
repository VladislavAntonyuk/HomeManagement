#include <ESP8266WiFi.h>
#include <ArduinoJson.h>
#include <Preferences.h>
#include <H4.h>
#include "Config.h"
#include <WifiHelper.h>
#include <DeviceApi.h>

// The device is online while the grid has power, and reports the grid voltage measured with a ZMPT101B module:
// VCC to 3V3, GND to GND, OUT to A0. A0 is the only analog input of the ESP8266, the D pins are digital only.
// The module outputs the mains waveform, scaled down by its potentiometer and centered at half of VCC.

#pragma region Configuration
const char* name = "power-detector";

const int analogPin = A0;

// 200 ms holds whole cycles at 50 Hz (10) and at 60 Hz (12), so a partial cycle does not skew the RMS.
const unsigned long SAMPLING_WINDOW_MS = 200;
const unsigned long MEASUREMENT_INTERVAL_MS = 5000;
// The reported voltage is the average of the last measurements, a minute with the interval above.
const size_t AVERAGED_MEASUREMENTS = 12;

const int ADC_MAX = 1023;
const int ADC_RAIL_MARGIN = 4;   // A sample this close to 0 or ADC_MAX means the waveform is cut off by the ADC
// The waveform is symmetric, so peaks that differ more than this from each other mean the op-amp of the module
// is saturated, which at 3.3 V happens on the top half first. Turn the potentiometer down then.
const float MAX_PEAK_ASYMMETRY = 0.2;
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

Preferences preferences;

const DeviceAction actions[] = {
  { "STATUS", "Get", "status" },
  { "CALIBRATE", "Post", "calibrate" }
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
  device.enableOta(otaPassword);
  device.begin({ mqttHost, mqttPort, mqttUsername, mqttPassword });

  measure();
  h4.every(MEASUREMENT_INTERVAL_MS, measure);
}

bool isCalibrated() {
  return voltsPerCount > 0;
}

void measure() {
  latest = sampleWaveform();
  // A clipped waveform reads too low, so it would pull the average down.
  if (!latest.isClipped) {
    rmsHistory[nextRms] = latest.rms;
    nextRms = (nextRms + 1) % AVERAGED_MEASUREMENTS;
    rmsCount = std::min(rmsCount + 1, AVERAGED_MEASUREMENTS);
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

  unsigned long start = millis();
  while (millis() - start < SAMPLING_WINDOW_MS) {
    int sample = analogRead(analogPin);
    sum += sample;
    sumOfSquares += sample * sample;
    count++;
    result.minimum = std::min(result.minimum, sample);
    result.maximum = std::max(result.maximum, sample);
  }

  float mean = (float)sum / count;
  float variance = (float)sumOfSquares / count - mean * mean;
  result.rms = sqrt(std::max(variance, 0.0f));

  float upperPeak = result.maximum - mean;
  float lowerPeak = mean - result.minimum;
  bool isAtRail = result.minimum <= ADC_RAIL_MARGIN || result.maximum >= ADC_MAX - ADC_RAIL_MARGIN;
  bool isAsymmetric = result.rms >= MIN_CALIBRATION_RMS
                      && fabs(upperPeak - lowerPeak) > MAX_PEAK_ASYMMETRY * std::max(upperPeak, lowerPeak);
  result.isClipped = isAtRail || isAsymmetric;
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
CommandResult handleCommand(const String& command) {
  if (command == "calibrate") {
    return calibrate();
  }

  return { false, "Unknown command '" + command + "'." };
}

// Takes the current grid voltage as calibrationVoltage from Config.h, so measure it with a multimeter first.
CommandResult calibrate() {
  Measurement measurement = sampleWaveform();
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
    doc["voltage"] = serialized(String(toVoltage(averageRms()), 1));
  }

  String out;
  serializeJson(doc, out);
  return out;
}
#pragma endregion
