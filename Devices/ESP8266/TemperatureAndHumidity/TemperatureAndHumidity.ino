#include <Wire.h>
#include <Adafruit_AHTX0.h>
#include <ESP8266WiFi.h>
#include <ArduinoJson.h>
#include <H4.h>
#include "Config.h"
#include <WifiHelper.h>
#include <DeviceApi.h>
#define INDOOR
// The indoor and the outdoor sensor run this sketch, so each gets its own name and MQTT client id:
// deploy-indoor.ps1 defines INDOOR and deploy-outdoor.ps1 defines OUTDOOR.
// For an upload from the Arduino IDE, add #define INDOOR or #define OUTDOOR above this line.
#if defined(INDOOR) && defined(OUTDOOR)
#error "Define only one of INDOOR and OUTDOOR."
#elif defined(INDOOR)
const char* name = "Indoor Temperature And Humidity";
#elif defined(OUTDOOR)
const char* name = "Outdoor Temperature And Humidity";
#else
#error "Define INDOOR or OUTDOOR, so the indoor and the outdoor sensor do not share an MQTT client id."
#endif

const DeviceAction actions[] = {
  { "STATUS", "Get", "status" }
};

H4 h4(9600);
MqttDevice device(name, actions, sizeof(actions) / sizeof(actions[0]));

// Конфігурація апаратної шини (Датчик AHT10)
#define AHT_SDA 4  // D2
#define AHT_SCL 5  // D1

Adafruit_AHTX0 aht;
bool isSensorReady = false;

void h4setup() {
  connectToWifi(ssid, password);

  // Ініціалізація AHT10 на апаратній шині
  Wire.begin(AHT_SDA, AHT_SCL);
  isSensorReady = aht.begin();
  if (!isSensorReady) {
    Serial.println(F("Помилка AHT10 на D2/D1"));
  }

  device.addTelemetry("status", readStatus);
  device.enableOta(otaPassword);
  device.begin({ mqttHost, mqttPort, mqttUsername, mqttPassword });
}

String readStatus() {
  JsonDocument doc;
  if (isSensorReady) {
    sensors_event_t humidity, temp;
    aht.getEvent(&humidity, &temp);

    doc["temperature"] = temp.temperature;
    doc["humidity"] = humidity.relative_humidity;
  } else {
    // The device stays reachable, so the error shows on the Devices page instead of the device going silent.
    doc["error"] = "AHT10 not found on D2/D1";
  }

  String out;
  serializeJson(doc, out);
  return out;
}
