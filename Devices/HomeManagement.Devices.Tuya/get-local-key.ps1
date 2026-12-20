<#
.SYNOPSIS
    Gets the local key of a Tuya device from the Tuya cloud, once after the device was paired in the Smart Life app.
.DESCRIPTION
    The device agents talk to the device on the local network, encrypted with its local key, and never call the cloud.
    The key changes when the device is paired again, so run this again then.
    See HomeManagement.Devices.Tuya/ReadMe.md for the cloud project the Access ID and Access Secret come from.
.EXAMPLE
    .\get-local-key.ps1 -AccessId <Access ID> -AccessSecret <Access Secret> -DeviceId <Device ID>
#>
param(
    [Parameter(Mandatory)] [string] $AccessId,
    [Parameter(Mandatory)] [string] $AccessSecret,
    [Parameter(Mandatory)] [string] $DeviceId,
    # OpenAPI endpoint of the data center of the Smart Life account, e.g. https://openapi.tuyaus.com for Western America.
    [string] $BaseUrl = 'https://openapi.tuyaeu.com'
)

$ErrorActionPreference = 'Stop'

function Get-Hex([byte[]] $bytes) {
    -join ($bytes | ForEach-Object { $_.ToString('x2') })
}

# https://developer.tuya.com/en/docs/iot/new-singnature
function Invoke-Tuya([string] $path, [string] $accessToken = '') {
    $timestamp = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds().ToString()
    $nonce = [Guid]::NewGuid().ToString('N')
    $emptyHash = Get-Hex ([Security.Cryptography.SHA256]::Create().ComputeHash([byte[]]@()))
    $stringToSign = "GET`n$emptyHash`n`n$path"
    $hmac = [Security.Cryptography.HMACSHA256]::new([Text.Encoding]::UTF8.GetBytes($AccessSecret))
    $sign = (Get-Hex $hmac.ComputeHash([Text.Encoding]::UTF8.GetBytes("$AccessId$accessToken$timestamp$nonce$stringToSign"))).ToUpperInvariant()

    $headers = @{ client_id = $AccessId; t = $timestamp; nonce = $nonce; sign_method = 'HMAC-SHA256'; sign = $sign }
    if ($accessToken) {
        $headers.access_token = $accessToken
    }

    $response = Invoke-RestMethod -Uri ($BaseUrl.TrimEnd('/') + $path) -Headers $headers
    if (-not $response.success) {
        throw "Tuya cloud error $($response.code): $($response.msg)"
    }

    $response.result
}

$token = (Invoke-Tuya '/v1.0/token?grant_type=1').access_token
$device = Invoke-Tuya "/v1.0/devices/$DeviceId" $token

[pscustomobject]@{
    Name = $device.name
    Model = $device.model
    DeviceId = $device.id
    LocalKey = $device.local_key
}
