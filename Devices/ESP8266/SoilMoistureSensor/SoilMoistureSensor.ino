#include <ESP8266WiFi.h>
#include <ArduinoJson.h>
#include <H4.h>
#include "Config.h"
#include <WifiHelper.h>
#include <DeviceApi.h>

#define SENSOR_PIN A0

#pragma region Configuration
const char* name = "SoilMoistureSensor";
#pragma endregion

#pragma region Globals
const DeviceAction actions[] = {
  { "STATUS", "Get", "status" }
};

H4 h4(9600);
MqttDevice device(name, actions, sizeof(actions) / sizeof(actions[0]));
#pragma endregion

void h4setup() {
  pinMode(SENSOR_PIN, INPUT);

  connectToWifi(ssid, password);

  device.addTelemetry("status", readStatus);
  device.enableOta(otaPassword);
  device.begin({ mqttHost, mqttPort, mqttUsername, mqttPassword });

  Serial.println("\n================================================");
  Serial.println("--- Automated Soil Moisture System Started ---");
  Serial.printf("Calibration Limits: Dry=%d | Wet=%d\n", adcDry, adcWet);
  Serial.printf("DRY below %d%%, WET above %d%%\n", dryBelowPercent, wetAbovePercent);
  Serial.println("================================================");
}

String readStatus() {
  long totalRaw = 0;
  const int samples = 10;

  // Smooth out readings to handle minor electrical noise
  for (int i = 0; i < samples; i++) {
    totalRaw += analogRead(SENSOR_PIN);
    delay(10);  // 10ms gap between samples
  }

  int avgRaw = totalRaw / samples;

  // Calculate voltage based on the ESP8266 3.3V ADC reference
  float voltage = (avgRaw * 3.3) / 1023.0;

  // Map and clamp the inverted range to 0-100%
  int moisturePercent = map(avgRaw, adcDry, adcWet, 0, 100);
  moisturePercent = constrain(moisturePercent, 0, 100);

  JsonDocument doc;
  doc["moisture"] = moisturePercent;
  if (moisturePercent < dryBelowPercent) {
    doc["state"] = "DRY";
  } else if (moisturePercent > wetAbovePercent) {
    doc["state"] = "WET";
  } else {
    doc["state"] = "OPTIMAL";
  }

  doc["adc"] = avgRaw;
  doc["voltage"] = serialized(String(voltage, 2));

  String out;
  serializeJson(doc, out);
  return out;
}
