# Uploads the firmware of the indoor temperature and humidity sensor over Wi-Fi.
# Asks for the IP address of the device, shown on the Devices page, unless it is passed with -Address.
# The board is a NodeMCU 1.0 (ESP-12E); pass another one with -Fqbn in ota-upload.ps1 if it differs.
param([Parameter(Mandatory, HelpMessage = "IP address of the device, shown on the Devices page")] [string] $Address)

& "$PSScriptRoot\..\..\ota-upload.ps1" -Sketch $PSScriptRoot -DeviceId indoor-temperature-and-humidity -Define INDOOR -Address $Address
