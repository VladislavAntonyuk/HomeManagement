# HomeManagement.Devices.Tuya

The connection to a Tuya Wi-Fi device on the local network, shared by the [plug](../HomeManagement.Devices.TuyaPlug/ReadMe.md) and [dehumidifier](../HomeManagement.Devices.TuyaDehumidifier/ReadMe.md) agents.
It talks to the device on TCP port 6668, without the Tuya cloud.
The [TuyaLan](https://github.com/puneet-swarup/tuya-lan-sdk) library does the Tuya local protocol: frames, encryption and the session key, for the protocol versions 3.3, 3.4 and 3.5.
`TuyaDevice` manages the connection with it.

`TuyaDevice` keeps one connection to the device while the agent runs.
It negotiates a session key, asks for all data points, and then receives every change the device pushes, e.g. when a button is pressed.
It sends a heartbeat every 10 seconds; when the device sends nothing for 30 seconds, or the connection drops, it reconnects, after 2 seconds at first and up to a minute apart.
The device is online while the connection is up, and the last data points stay while it is not.

A command waits for the device to push the new value, because the device acknowledges every command, also one it ignores, e.g. the Arete Two in night mode.

TuyaLan's own connection, `TuyaLocalDevice`, is not used: version 3.1.0 drops the pushes of 3.5 devices.
Its session decodes them with the 15-byte version header still in front of the JSON, which `TuyaDevice` skips, and it misses the return code of 3.5 answers unless told that every answer has one.

Data points are numbered locally, e.g. `1` for the switch of a plug, where the cloud names them, e.g. `switch_1`.
The data point list of the cloud project shows both, see below.

The Meaco Arete Two speaks 3.5.
It takes a second local connection while the agent is connected, but older devices take only one, so stop the agent on the hub before running it from Visual Studio or Aspire if a device refuses the connection.
The Smart Life app keeps working through the cloud.

## Settings

The agents read them from the `Tuya` section:

```json
"Tuya": {
  "Host": "192.168.50.10",
  "DeviceId": "<Device ID>",
  "LocalKey": "<local key>",
  "Version": "3.5"
}
```

- `Host`: IP address or host name of the device.
  Reserve its address in the DHCP settings of the router, so it keeps it.
- `DeviceId`: the Tuya id of the device.
- `LocalKey`: the 16-character key the device encrypts its messages with, see below.
- `Version`: the protocol version, 3.5 by default.
  When it or the key is wrong, the device closes the connection, and the agent logs that with a hint to check them.

## Local key

The device gets its local key when it is paired in the Smart Life or Tuya Smart app, and only the Tuya cloud tells it.
Get it once with a cloud project, and again after the device is paired again, which changes it.
The agents never call the cloud.

The device must be added in the Smart Life or Tuya Smart app, not only in Apple Home or Google Home through Matter.

1. Sign in at [platform.tuya.com](https://platform.tuya.com) and open **Cloud > Development > Create Cloud Project**.
2. Choose the **Smart Home** development method and the data center of the app account, e.g. **Central Europe**.
   Keep the default API services, which include **IoT Core**.
3. Open the project, go to **Devices > Link App Account > Add App Account** and scan the QR code in the app (**Me**, then the scan icon).
   Every device of the account appears in the device list with its **Device ID**.
4. Copy the **Access ID** and **Access Secret** from the project **Overview**.
5. Run from this folder:

   ```powershell
   .\get-local-key.ps1 -AccessId <Access ID> -AccessSecret <Access Secret> -DeviceId <Device ID>
   ```

   Add `-BaseUrl` for another data center than Central Europe, e.g. `https://openapi.tuyaus.com` for Western America.

The IoT Core trial of the project may expire: the agents keep working, only the script needs it.
The numbers of the data points are in the project, under **Devices**, **Debug Device**, or in the `dp_id` of each property from the thing model API.
