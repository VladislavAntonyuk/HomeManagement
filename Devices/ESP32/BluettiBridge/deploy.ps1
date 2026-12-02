# Uploads the firmware of the Bluetti bridge (ESP32-C6) over Wi-Fi.
# Asks for the IP address of the device, shown on the Devices page, unless it is passed with -Address.
param([Parameter(Mandatory, HelpMessage = "IP address of the device, shown on the Devices page")] [string] $Address)

& "$PSScriptRoot\..\..\ota-upload.ps1" -Sketch $PSScriptRoot -DeviceId bluetti -Fqbn "esp32:esp32:esp32c6:FlashSize=16M,PartitionScheme=app3M_fat9M_16MB,CDCOnBoot=cdc" -Address $Address
