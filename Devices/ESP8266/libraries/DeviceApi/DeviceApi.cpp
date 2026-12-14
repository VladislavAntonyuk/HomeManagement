#include "DeviceApi.h"

#include <ArduinoJson.h>
#include <ArduinoOTA.h>
#if defined(ARDUINO_ARCH_ESP32)
#include <WiFi.h>
#else
#include <ESP8266WiFi.h>
#endif

static const char* const InfoKey = "info";
static const char* const RestartKey = "restart";
static const char* const ShutdownKey = "shutdown";
static const char* const Online = "online";
static const char* const Offline = "offline";
static const uint8_t QoS = 1;
static const char* const On = "on";
static const char* const Off = "off";

// Same rules as HomeManagement.Shared.ActionParameter.TryNormalize; returns an error, or an empty string.
static String normalizeValue(const ActionParameter& parameter, const String& value, String& normalized) {
  String text = value;
  text.trim();
  if (text.length() == 0) {
    return "A value is required.";
  }

  switch (parameter.kind) {
    case ParameterKind::Toggle:
      text.toLowerCase();
      if (text == On || text == "true" || text == "1") {
        normalized = On;
      } else if (text == Off || text == "false" || text == "0") {
        normalized = Off;
      } else {
        return "'" + value + "' is not on or off.";
      }

      return "";
  }

  return "Unknown parameter kind.";
}

static const char* kindName(ParameterKind kind) {
  switch (kind) {
    case ParameterKind::Toggle:
      return "Toggle";
  }

  return "";
}

// Same rules as HomeManagement.Shared.DeviceTopics.ToDeviceId, e.g. "Temperature And Humidity" -> "temperature-and-humidity".
static String toDeviceId(const char* name) {
  String source(name);
  source.trim();
  source.toLowerCase();

  String id;
  for (size_t i = 0; i < source.length(); i++) {
    char c = source[i];
    if (isAlphaNumeric(c) || c == '-' || c == '_') {
      id += c;
    } else if (id.length() > 0 && id[id.length() - 1] != '-') {
      id += '-';
    }
  }

  while (id.endsWith("-")) {
    id.remove(id.length() - 1);
  }

  return id;
}

MqttDevice::MqttDevice(const char* name, const DeviceAction* actions, size_t actionCount)
  : _name(name), _actions(actions), _actionCount(actionCount), _deviceId(toDeviceId(name)) {
}

void MqttDevice::setActions(const DeviceAction* actions, size_t actionCount) {
  _actions = actions;
  _actionCount = actionCount;
  if (_isConnected) {
    publishTwin();
  }
}

void MqttDevice::onCommand(CommandHandler handler) {
  _commandHandler = handler;
}

void MqttDevice::addTelemetry(const char* key, TelemetryReader reader) {
  _telemetry.push_back({ key, reader });
}

void MqttDevice::onPowerOff(PowerOffHandler handler) {
  _powerOffHandler = handler;
}

void MqttDevice::setTelemetryInterval(uint32_t intervalMs) {
  _telemetryIntervalMs = intervalMs;
}

void MqttDevice::enableOta(const char* password) {
  _otaPassword = password;
}

bool MqttDevice::isConnected() const {
  return _isConnected;
}

const String& MqttDevice::deviceId() const {
  return _deviceId;
}

void MqttDevice::begin(const MqttSettings& settings) {
  _bootMillis = millis();
  _url = String(settings.host) + ":" + settings.port;

  _mqtt.onConnect([this](H4AMC_ConnackParam) { onConnected(); });
  _mqtt.onDisconnect([this] {
    _isConnected = false;
    Serial.println("Disconnected from MQTT broker.");
  });
  _mqtt.onError([](int error, int info) {
    Serial.printf("MQTT error %d, info %d.\n", error, info);
  });
  _mqtt.onMessage([this](const char* topic, const uint8_t* payload, size_t length, H4AMC_MessageOptions options) {
    handleMessage(topic, payload, length, options);
  });

  String statusTopic = topic("status");
  _mqtt.setWill(statusTopic.c_str(), QoS, Offline, H4AMC_WillOptions(true));
  _mqtt.connect(_url.c_str(), settings.username, settings.password, _deviceId.c_str());

  h4.every(_telemetryIntervalMs, [this] {
    if (_isConnected) {
      publishAllTelemetry();
    }
  });

  beginOta();
}

void MqttDevice::beginOta() {
  if (_otaPassword == nullptr) {
    return;
  }

  if (strlen(_otaPassword) == 0) {
    Serial.println("OTA is disabled, because the OTA password is empty.");
    return;
  }

  ArduinoOTA.setHostname(_deviceId.c_str());
  ArduinoOTA.setPassword(_otaPassword);
  ArduinoOTA.onStart([this] {
    Serial.println("OTA update started.");
    if (_powerOffHandler) {
      _powerOffHandler();
    }

    if (_isConnected) {
      publish(topic("status"), Offline, true);
    }
  });
  ArduinoOTA.onProgress([](unsigned int progress, unsigned int total) {
    static unsigned int lastPercent = 100;
    unsigned int percent = total == 0 ? 0 : progress * 100 / total;
    if (percent / 10 != lastPercent / 10) {
      lastPercent = percent;
      Serial.printf("OTA update %u%%.\n", percent);
    }
  });
  ArduinoOTA.onEnd([] {
    Serial.println("OTA update finished, restarting.");
  });
  ArduinoOTA.onError([this](ota_error_t error) {
    Serial.printf("OTA update failed with error %u.\n", error);
    if (_isConnected) {
      publish(topic("status"), Online, true);
    }
  });
  ArduinoOTA.begin();
  Serial.printf("OTA is ready as '%s'.\n", _deviceId.c_str());

  // The upload itself runs inside handle(), which restarts the device when it succeeds.
  h4.every(100, [] { ArduinoOTA.handle(); });
}

void MqttDevice::publishTelemetry(const char* key) {
  if (!_isConnected) {
    return;
  }

  if (strcmp(key, InfoKey) == 0) {
    publish(topic("telemetry/") + InfoKey, buildInfoJson(), true);
    return;
  }

  for (const Telemetry& telemetry : _telemetry) {
    if (strcmp(telemetry.key, key) != 0) {
      continue;
    }

    String value = telemetry.reader();
    if (value.length() > 0) {
      publish(topic("telemetry/") + key, value, true);
    }

    return;
  }
}

void MqttDevice::onConnected() {
  _isConnected = true;
  Serial.printf("Connected to MQTT broker %s as '%s'.\n", _url.c_str(), _deviceId.c_str());

  _mqtt.subscribe(topic("commands/#").c_str(), H4AMC_SubscriptionOptions(QoS));
  publishTwin();
  publish(topic("status"), Online, true);
  publishAllTelemetry();
}

void MqttDevice::publishTwin() {
  static const DeviceAction builtInActions[] = {
    { "RESTART", "Post", RestartKey },
    { "SHUTDOWN", "Post", ShutdownKey }
  };

  JsonDocument doc;
  doc["name"] = _name;
  JsonArray actions = doc["actions"].to<JsonArray>();
  for (const DeviceAction& action : builtInActions) {
    JsonObject item = actions.add<JsonObject>();
    item["action"] = action.action;
    item["commandType"] = action.commandType;
    item["command"] = action.command;
  }

  for (size_t i = 0; i < _actionCount; i++) {
    JsonObject item = actions.add<JsonObject>();
    item["action"] = _actions[i].action;
    item["commandType"] = _actions[i].commandType;
    item["command"] = _actions[i].command;
    if (const ActionParameter* parameter = _actions[i].parameter) {
      JsonObject value = item["parameter"].to<JsonObject>();
      value["kind"] = kindName(parameter->kind);
      if (parameter->stateKey != nullptr) {
        value["stateKey"] = parameter->stateKey;
      }

      if (parameter->statePath != nullptr) {
        value["statePath"] = parameter->statePath;
      }
    }
  }

  String json;
  serializeJson(doc, json);
  publish(topic("twin"), json, true);
}

void MqttDevice::publishAllTelemetry() {
  publishTelemetry(InfoKey);
  for (const Telemetry& telemetry : _telemetry) {
    publishTelemetry(telemetry.key);
  }
}

void MqttDevice::handleMessage(const char* topicName, const uint8_t* payloadData, size_t length, H4AMC_MessageOptions options) {
  String receivedTopic(topicName);
  String commandsPrefix = topic("commands/");
  if (!receivedTopic.startsWith(commandsPrefix)) {
    return;
  }

  String command = receivedTopic.substring(commandsPrefix.length());
  String payload;
  payload.concat(reinterpret_cast<const char*>(payloadData), length);
  MQTT5PublishProperties& properties = options.getProperties();
  H4AMC_BinaryData correlationData = properties.correlation_data;
  std::string responseTopic = properties.response_topic;

  if (!correlationData.empty() && !markHandled(correlationData)) {
    Serial.printf("Skipping duplicate command '%s'.\n", command.c_str());
    return;
  }

  // The MQTT receive path already takes much of the 4 KB loop stack, so a command that publishes or writes flash
  // overflows it. Run the command from the top of the H4 loop instead.
  h4.queueFunction([this, command, payload, correlationData, responseTopic] { executeCommand(command, payload, correlationData, responseTopic); });
}

void MqttDevice::executeCommand(const String& command, const String& payload, const H4AMC_BinaryData& correlationData, const std::string& responseTopic) {
  bool isPowerOff = command == RestartKey || command == ShutdownKey;
  CommandResult result = isPowerOff
                           ? CommandResult{ true, command == RestartKey ? "Restarting" : "Shutting down" }
                           : execute(command, payload);
  Serial.printf("Command '%s' executed. Success: %s. %s\n", command.c_str(), result.isSuccess ? "true" : "false", result.output.c_str());

  if (!responseTopic.empty()) {
    JsonDocument response;
    response["isSuccess"] = result.isSuccess;
    response["output"] = result.output;

    String json;
    serializeJson(response, json);
    publish(String(responseTopic.c_str()), json, false, MQTT5PublishProperties(0, 0, {}, {}, correlationData));
  }

  if (isPowerOff) {
    powerOff(command == RestartKey);
  }
}

CommandResult MqttDevice::execute(const String& command, const String& payload) {
  if (!_commandHandler) {
    return { false, "Unknown command '" + command + "'." };
  }

  const DeviceAction* action = findAction(command);
  if (action == nullptr || action->parameter == nullptr) {
    return _commandHandler(command, "");
  }

  // The payload is {"value":"on"}; the hub checked the value already, but a device must not trust it.
  JsonDocument request;
  String value;
  if (payload.length() > 0 && !deserializeJson(request, payload) && request["value"].is<const char*>()) {
    value = request["value"].as<const char*>();
  }

  String normalized;
  String error = normalizeValue(*action->parameter, value, normalized);
  if (error.length() > 0) {
    return { false, String("Invalid value for ") + action->action + ": " + error };
  }

  return _commandHandler(command, normalized);
}

const DeviceAction* MqttDevice::findAction(const String& command) const {
  for (size_t i = 0; i < _actionCount; i++) {
    if (command == _actions[i].command && strcmp(_actions[i].commandType, "Post") == 0) {
      return &_actions[i];
    }
  }

  return nullptr;
}

bool MqttDevice::markHandled(const H4AMC_BinaryData& requestId) {
  for (const H4AMC_BinaryData& handled : _handledRequests) {
    if (handled == requestId) {
      return false;
    }
  }

  _handledRequests[_nextHandledRequest] = requestId;
  _nextHandledRequest = (_nextHandledRequest + 1) % HandledRequestCount;
  return true;
}

void MqttDevice::powerOff(bool restart) {
  if (_powerOffHandler) {
    _powerOffHandler();
  }

  // The last will is only sent on an unexpected disconnect.
  publish(topic("status"), Offline, true);

  // Give the response and the status time to be sent before the connection closes.
  h4.once(500, [this] { _mqtt.disconnect(); });
  h4.once(1000, [restart] {
    if (restart) {
      ESP.restart();
    } else {
#if defined(ARDUINO_ARCH_ESP32)
      esp_deep_sleep_start();
#else
      ESP.deepSleep(0);
#endif
    }
  });
}

void MqttDevice::publish(const String& topicName, const String& payload, bool retained, MQTT5PublishProperties properties) {
  _mqtt.publish(topicName.c_str(), payload.c_str(), payload.length(), QoS, H4AMC_PublishOptions(retained, properties));
}

String MqttDevice::topic(const char* kind) const {
  return "home/devices/" + _deviceId + "/" + kind;
}

String MqttDevice::buildInfoJson() const {
  JsonDocument doc;
  doc["name"] = _name;
  doc["address"] = WiFi.localIP().toString();

  JsonObject metrics = doc["metrics"].to<JsonObject>();
  metrics["UptimeSeconds"] = String((millis() - _bootMillis) / 1000UL);
  metrics["FreeHeap"] = String(ESP.getFreeHeap());
  metrics["Rssi"] = String(WiFi.RSSI());

  String json;
  serializeJson(doc, json);
  return json;
}
