#include <ESP8266WiFi.h>
#include <ArduinoJson.h>
#include <H4.h>
#include "Config.h"
#include <WifiHelper.h>
#include <DeviceApi.h>

#pragma region Configuration
const char* name = "WaterPump";

const uint32_t SAFETY_CHECK_INTERVAL_MS = 250;
#pragma endregion

#pragma region Globals
const DeviceAction actions[] = {
  { "ON", "Post", "pump/on" },
  { "OFF", "Post", "pump/off" },
  { "STATUS", "Get", "status" }
};

H4 h4(9600);
MqttDevice device(name, actions, sizeof(actions) / sizeof(actions[0]));

bool isRunning = false;
unsigned long startedAt = 0;
// Duration of the last run, reported while the pump is stopped.
unsigned long lastRunMs = 0;
// Why the pump last stopped: boot, manual, timeout, disconnect or shutdown.
const char* stopReason = "boot";
#pragma endregion

void h4setup() {
  // Set the level before switching the pin to output, so the relay does not click on at boot.
  setRelay(false);
  pinMode(pumpPin, OUTPUT);

  connectToWifi(ssid, password);

  device.onCommand(handleCommand);
  device.addTelemetry("status", readStatus);
  device.onPowerOff([] { stopPump("shutdown"); });
  device.enableOta(otaPassword);
  device.begin({ mqttHost, mqttPort, mqttUsername, mqttPassword });

  // The safety stops run on the device, so they work even when the hub or the broker is unreachable.
  h4.every(SAFETY_CHECK_INTERVAL_MS, checkSafety);
  Serial.printf("Pump on pin %d, maximum run time %u s.\n", pumpPin, maxRunSeconds);
}

void setRelay(bool on) {
  digitalWrite(pumpPin, on == relayActiveLow ? LOW : HIGH);
}

void startPump() {
  setRelay(true);
  isRunning = true;
  startedAt = millis();
  stopReason = nullptr;
  Serial.println("Pump started.");
}

void stopPump(const char* reason) {
  setRelay(false);
  if (!isRunning) {
    return;
  }

  isRunning = false;
  lastRunMs = millis() - startedAt;
  stopReason = reason;
  Serial.printf("Pump stopped: %s after %lu s.\n", reason, lastRunMs / 1000);
}

void checkSafety() {
  if (!isRunning) {
    return;
  }

  if (millis() - startedAt >= maxRunSeconds * 1000UL) {
    stopPump("timeout");
    device.publishTelemetry("status");
  } else if (!device.isConnected() || WiFi.status() != WL_CONNECTED) {
    // Nobody could switch the pump off, so stop it. The status is published once the device is connected again.
    stopPump("disconnect");
  }
}

#pragma region Commands
CommandResult handleCommand(const String& command, const String&) {
  if (command == "pump/on") {
    // Another ON does not restart the timer, so repeated commands cannot keep the pump running past maxRunSeconds.
    if (!isRunning) {
      startPump();
      device.publishTelemetry("status");
    }

    return { true, readStatus() };
  }

  if (command == "pump/off") {
    if (isRunning) {
      stopPump("manual");
      device.publishTelemetry("status");
    }

    return { true, readStatus() };
  }

  return { false, "Unknown command '" + command + "'." };
}

String readStatus() {
  JsonDocument doc;
  doc["running"] = isRunning;
  doc["runSeconds"] = (isRunning ? millis() - startedAt : lastRunMs) / 1000;
  doc["maxRunSeconds"] = maxRunSeconds;
  if (stopReason != nullptr) {
    doc["stopReason"] = stopReason;
  } else {
    doc["stopReason"] = nullptr;
  }

  String json;
  serializeJson(doc, json);
  return json;
}
#pragma endregion Commands
