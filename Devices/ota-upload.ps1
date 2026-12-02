<#
.SYNOPSIS
Compiles a sketch and uploads it to a device over Wi-Fi (ArduinoOTA).

.DESCRIPTION
Sends the firmware straight to the IP address of the device. Unlike the network ports of the Arduino IDE and
arduino-cli, this does not need mDNS discovery, which often misses ESP8266 devices. The password is read from otaPassword in the sketch's Config.h.
Every device has a deploy.ps1 next to its sketch that calls this script with its parameters.

.EXAMPLE
.\ota-upload.ps1 -Sketch ESP8266\CODetector -DeviceId codetector -Address 192.168.50.98
#>
param(
    [Parameter(Mandatory)] [string] $Sketch,
    # The device id, the name of the device in lowercase with dashes, e.g. codetector or power-detector.
    [Parameter(Mandatory)] [string] $DeviceId,
    # IP address of the device, shown on the Devices page.
    [Parameter(Mandatory)] [string] $Address,
    [string] $Fqbn = "esp8266:esp8266:nodemcuv2",
    # Preprocessor symbols defined for the sketch, e.g. OUTDOOR.
    [string[]] $Define = @(),
    # Defaults to otaPassword in the sketch's Config.h.
    [string] $Password
)

# Not "Stop": Windows PowerShell turns the warnings arduino-cli writes to stderr into errors then.
$sketchPath = Resolve-Path (Join-Path $PSScriptRoot $Sketch) -ErrorAction SilentlyContinue
if (-not $sketchPath) {
    $sketchPath = Resolve-Path $Sketch -ErrorAction Stop
}

$sketchName = Split-Path $sketchPath -Leaf

if (-not $Password) {
    $config = Join-Path $sketchPath "Config.h"
    if (-not (Test-Path $config)) {
        throw "Config.h not found in $sketchPath. Create it from Config.h.example or pass -Password."
    }

    $match = Select-String -Path $config -Pattern 'otaPassword\s*=\s*"([^"]*)"'
    if (-not $match -or -not $match.Matches[0].Groups[1].Value) {
        throw "otaPassword is missing or empty in $config, so the device does not accept OTA uploads."
    }

    $Password = $match.Matches[0].Groups[1].Value
}

Write-Host "Deploying $sketchName to $DeviceId ($Address)."

$arduinoCli = "C:\Program Files\Arduino IDE\resources\app\lib\backend\resources\arduino-cli.exe"
if (-not (Test-Path $arduinoCli)) {
    $arduinoCli = (Get-Command arduino-cli -ErrorAction Stop).Source
}

# A private build folder per device, so the build never mixes with the sketch cache of the Arduino IDE
# or with a build of the same sketch for another device.
$buildPath = Join-Path $env:TEMP "ota-build\$DeviceId"

$compileArgs = @("compile", "--fqbn", $Fqbn, "--build-path", $buildPath)
if ($Define.Count -gt 0) {
    $flags = ($Define | ForEach-Object { "-D$_" }) -join " "
    $compileArgs += @("--build-property", "compiler.cpp.extra_flags=$flags")
}

& $arduinoCli @compileArgs $sketchPath
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed."
}

$binary = Join-Path $buildPath "$sketchName.ino.bin"
$packages = Join-Path $env:LOCALAPPDATA "Arduino15\packages"
$vendor = $Fqbn.Split(":")[0]

if ($vendor -eq "esp8266") {
    $platform = Get-ChildItem (Join-Path $packages "esp8266\hardware\esp8266") -Directory | Sort-Object Name | Select-Object -Last 1
    $python = Get-ChildItem (Join-Path $packages "esp8266\tools\python3") -Recurse -Filter python3.exe | Select-Object -First 1
    $espota = Join-Path $platform.FullName "tools\espota.py"
    & $python.FullName -I $espota -r -i $Address -p 8266 "--auth=$Password" -f $binary
} elseif ($vendor -eq "esp32") {
    $platform = Get-ChildItem (Join-Path $packages "esp32\hardware\esp32") -Directory | Sort-Object Name | Select-Object -Last 1
    $espota = Join-Path $platform.FullName "tools\espota.exe"
    & $espota -r -i $Address -p 3232 "--auth=$Password" -f $binary
} else {
    throw "Unsupported board '$Fqbn'. Use an esp8266 or esp32 board."
}

if ($LASTEXITCODE -ne 0) {
    throw "Upload failed. Check that the device is online, the password matches, and the firewall allows python3.exe (ESP8266) or espota.exe (ESP32) to accept connections."
}

Write-Host "Deployed $sketchName to $DeviceId. The device restarts with the new firmware."
