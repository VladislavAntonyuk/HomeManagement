#include <WiFi.h>
#include <ArduinoJson.h>
#include <H4.h>
#include <Preferences.h>
#include "Config.h"
#include "Bluetti.h"
#include <WifiHelper.h>
#include <DeviceApi.h>

const char* name = "Bluetti";

// The switches show the current state from the status telemetry.
const ActionParameter pollingParameter = { ParameterKind::Toggle, "status", "$.polling" };
const ActionParameter acParameter = { ParameterKind::Toggle, "status", "$.acOutput" };
// const ActionParameter dcParameter = { ParameterKind::Toggle, "status", "$.dcOutput" };

const DeviceAction actions[] = {
  { "STATUS", "Get", "status" },
  { "POLLING", "Post", "polling", &pollingParameter },
  { "AC", "Post", "ac", &acParameter },
  // { "DC", "Post", "dc", &dcParameter },
};

const uint32_t pollIntervalMs = 10000;
const uint32_t changeCheckIntervalMs = 1000;

H4 h4(115200);
MqttDevice device(name, nullptr, 0);
BluettiClient bluetti;
Preferences preferences;
String publishedStatus;

void h4setup() {
  connectToWifi(ssid, password);

  preferences.begin("bluetti");
  // Kept across restarts, so a restart at night does not start polling again.
  bluetti.begin(bluettiAddress, pollIntervalMs, preferences.getBool("polling", true));

  device.setActions(actions, std::size(actions));
  device.onCommand(handleCommand);
  device.addTelemetry("status", [] {
    publishedStatus = readStatus();
    return publishedStatus;
  });
  device.enableOta(otaPassword);
  device.begin({ mqttHost, mqttPort, mqttUsername, mqttPassword });

  // The power station is polled in its own task, so the status is published from here as soon as it changes.
  h4.every(changeCheckIntervalMs, [] {
    if (readStatus() != publishedStatus) {
      device.publishTelemetry("status");
    }
  });
}

#pragma region Commands
// state is "on" or "off": DeviceApi checks it against the parameter of the action.
CommandResult handleCommand(const String& output, const String& state) {
  if (output != "polling" && output != "ac" && output != "dc") {
    return { false, "Unknown command '" + output + "'." };
  }

  if (output == "polling") {
    bool isPolling = state == "on";
    preferences.putBool("polling", isPolling);
    bluetti.setPolling(isPolling);
    return { true, "Polling " + state };
  }

  String error;
  if (!bluetti.setOutput(output == "ac" ? BluettiOutput::Ac : BluettiOutput::Dc, state == "on", error)) {
    return { false, error };
  }

  return { true, output + " output " + state };
}

String readStatus() {
  BluettiStatus status = bluetti.status();

  JsonDocument doc;
  doc["polling"] = status.isPolling;
  doc["connected"] = status.isConnected;
  if (status.model.length() > 0) {
    doc["model"] = status.model;
    doc["serialNumber"] = status.serialNumber;
    // doc["encrypted"] = status.isEncrypted;
  }

  // setText(doc, "bmsVersion", status.bmsVersion);
  // setText(doc, "wifiName", status.wifiName);

  setNumber(doc, "batteryPercent", status.batteryPercent);
  setNumber(doc, "acInputPower", status.acInputPower);
  setDecimal(doc, "acInputVoltage", status.acInputVoltage);
  setDecimal(doc, "acInputCurrent", status.acInputCurrent);
  setNumber(doc, "dcInputPower", status.dcInputPower);
  setNumber(doc, "acOutputPower", status.acOutputPower);
  setNumber(doc, "dcOutputPower", status.dcOutputPower);
  setDecimal(doc, "acOutputVoltage", status.acOutputVoltage);
  setDecimal(doc, "acOutputFrequency", status.acOutputFrequency);
  if (status.timeRemainingMinutes >= 0) {
    // Whole seconds, which the hub shows as a duration such as "16 d 4 h".
    doc["timeRemainingSeconds"] = status.timeRemainingMinutes * 60;
    // The time remaining is until full while charging and until empty while discharging, which the inputs and outputs tell apart.
    int input = std::max(status.acInputPower, 0) + std::max(status.dcInputPower, 0);
    int output = std::max(status.acOutputPower, 0) + std::max(status.dcOutputPower, 0);
    doc["charging"] = input > output;
  }
  for (size_t i = 0; i < 2; i++) {
    const BluettiSolarInput& input = status.solarInputs[i];
    if (input.power >= 0) {
      JsonObject solar = doc["solar" + String(i + 1)].to<JsonObject>();
      solar["power"] = input.power;
      solar["voltage"] = serialized(String(input.voltage, 1));
      solar["current"] = serialized(String(input.current, 1));
    }
  }

  if (status.acOutputOn >= 0) {
    doc["acOutput"] = status.acOutputOn ? "on" : "off";
  }

  if (status.dcOutputOn >= 0) {
    doc["dcOutput"] = status.dcOutputOn ? "on" : "off";
  }

  setEco(doc, "acEco", status.acEco);
  setEco(doc, "dcEco", status.dcEco);
  setText(doc, "chargingMode", status.chargingMode);
  if (status.powerLifting >= 0) {
    doc["powerLifting"] = status.powerLifting ? "on" : "off";
  }

  // setNumber(doc, "batteryRangeStart", status.batteryRangeStart);
  // setNumber(doc, "batteryRangeEnd", status.batteryRangeEnd);

  // setText(doc, "displayTimeout", status.displayTimeout);
  setText(doc, "error", status.error);

  String json;
  serializeJson(doc, json);
  return json;
}

void setNumber(JsonVariant target, const char* key, int value) {
  if (value >= 0) {
    target[key] = value;
  }
}

void setText(JsonDocument& doc, const char* key, const String& value) {
  if (value.length() > 0) {
    doc[key] = value;
  }
}

void setEco(JsonDocument& doc, const char* key, const BluettiEco& eco) {
  if (eco.isOn < 0 && eco.hours < 0 && eco.minPower < 0) {
    return;
  }

  JsonObject object = doc[key].to<JsonObject>();
  if (eco.isOn >= 0) {
    object["state"] = eco.isOn ? "on" : "off";
  }

  // setNumber(object, "hours", eco.hours);
  // setNumber(object, "minPower", eco.minPower);
}

// One decimal, the precision of the registers.
void setDecimal(JsonDocument& doc, const char* key, float value) {
  if (value >= 0) {
    doc[key] = serialized(String(value, 1));
  }
}
#pragma endregion Commands
