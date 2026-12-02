#include <ESP8266WiFi.h>
#include <ArduinoJson.h>
#include <H4.h>
#include <algorithm>
#include "Config.h"
#include <WifiHelper.h>
#include <DeviceApi.h>

const int TRIG_PIN = 4; // D2 (GPIO4)
const int ECHO_PIN = 5; // D1 (GPIO5)

#pragma region Configuration
const char* name = "WellWaterLevel";

const int SAMPLES = 7;
// A reading needs a majority of valid echoes, otherwise the surface is not seen reliably.
const int MIN_VALID_SAMPLES = SAMPLES / 2 + 1;
// Speed of sound at about +10°C in a well, in cm per microsecond.
const float SOUND_CM_PER_US = 0.03373;
// Waterproof ultrasonic sensors (JSN-SR04T, AJ-SR04M) cannot see closer than this.
const float SENSOR_MIN_DISTANCE_CM = 20.0;
#pragma endregion

#pragma region Globals
const DeviceAction actions[] = {
  { "STATUS", "Get", "status" }
};

H4 h4(9600);
MqttDevice device(name, actions, sizeof(actions) / sizeof(actions[0]));
#pragma endregion

void h4setup() {
  pinMode(TRIG_PIN, OUTPUT);
  digitalWrite(TRIG_PIN, LOW);
  pinMode(ECHO_PIN, INPUT);

  connectToWifi(ssid, password);

  device.addTelemetry("status", readStatus);
  device.enableOta(otaPassword);
  device.begin({ mqttHost, mqttPort, mqttUsername, mqttPassword });
  Serial.println("Setup initialized...");
}

// The median of several pings, or -1 when too few of them returned a plausible echo.
float readDistanceCm(int& validSamples) {
  // Echoes from beyond the bottom of the well are reflections from the walls.
  const float maxDistanceCm = sensorToBottomCm + 10.0;
  const unsigned long timeoutUs = (unsigned long)(maxDistanceCm * 2.0 / SOUND_CM_PER_US) + 1000;

  float distances[SAMPLES];
  validSamples = 0;

  for (int i = 0; i < SAMPLES; i++) {
    digitalWrite(TRIG_PIN, LOW);
    delayMicroseconds(2);
    digitalWrite(TRIG_PIN, HIGH);
    delayMicroseconds(10);
    digitalWrite(TRIG_PIN, LOW);

    unsigned long duration = pulseIn(ECHO_PIN, HIGH, timeoutUs);
    float distance = duration * SOUND_CM_PER_US / 2.0;

    if (duration > 0 && distance >= SENSOR_MIN_DISTANCE_CM && distance <= maxDistanceCm) {
      distances[validSamples++] = distance;
    }

    // Let the echoes of the previous ping fade, whether it timed out or not.
    delay(80);
  }

  if (validSamples < MIN_VALID_SAMPLES) {
    return -1.0;
  }

  std::sort(distances, distances + validSamples);
  return validSamples % 2 == 1
    ? distances[validSamples / 2]
    : (distances[validSamples / 2 - 1] + distances[validSamples / 2]) / 2.0;
}

String readStatus() {
  int validSamples = 0;
  float distanceCm = readDistanceCm(validSamples);

  JsonDocument doc;
  if (distanceCm < 0) {
    doc["error"] = "NoStableEcho";
    doc["detail"] = "Failed to get a stable ultrasonic echo from the water surface. Check for condensation or wall interference.";
    doc["validSamples"] = validSamples;
  } else {
    float levelCm = std::max(sensorToBottomCm - distanceCm, 0.0f);
    float fullLevelCm = sensorToBottomCm - SENSOR_MIN_DISTANCE_CM;
    float percent = (levelCm - minLevelCm) * 100.0 / (fullLevelCm - minLevelCm);
    // Volume of the water column: the cross-section in cm² times the level in cm is cm³, and 1000 cm³ is a liter.
    float radiusCm = wellDiameterCm / 2.0;
    float liters = PI * radiusCm * radiusCm * levelCm / 1000.0;

    doc["distanceToWaterCm"] = serialized(String(distanceCm, 1));
    doc["levelCm"] = serialized(String(levelCm, 1));
    doc["levelPercent"] = (int)roundf(constrain(percent, 0.0f, 100.0f));
    doc["liters"] = (int)roundf(liters);
    doc["belowMinLevel"] = levelCm < minLevelCm;
  }

  String out;
  serializeJson(doc, out);
  return out;
}
