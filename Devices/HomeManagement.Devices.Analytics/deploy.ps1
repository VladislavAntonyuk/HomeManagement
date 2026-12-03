param(
    # SSH target of the machine that runs the analytics device, by default the hub, which also runs the MQTT broker and has the NPU.
    [string] $Target = 'vladislav@home-management.local',
    [string] $Runtime = 'linux-arm64',
    # Also downloads the RKLLM runtime and the language model into ~/rkllm. Needed once, and to change the model.
    [switch] $Llm
)

$ErrorActionPreference = 'Stop'

function Invoke-Checked([scriptblock] $command) {
    & $command
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code ${LASTEXITCODE}: $command"
    }
}

$publish = Join-Path $PSScriptRoot 'bin/Release/net11.0/publish'
if (Test-Path $publish) {
    Remove-Item $publish -Recurse -Force
}

Invoke-Checked { dotnet publish $PSScriptRoot -c Release -r $Runtime --self-contained false -o $publish }
# appsettings.Development.json, when it exists, holds the settings of the deployed device and is not committed.
$settings = Join-Path $PSScriptRoot 'appsettings.Development.json'
if (Test-Path $settings) {
    Copy-Item $settings (Join-Path $publish 'appsettings.json') -Force
}

$remote = '~/Projects/HomeManagement.Devices.Analytics.new'
Invoke-Checked { ssh $Target "rm -rf $remote" }
Invoke-Checked { scp -r $publish "${Target}:$remote" }
# install.sh swaps the folders and (re)writes the systemd unit; setup-llm.sh is then in the installed folder.
$commands = "bash $remote/install.sh"
if ($Llm) {
    $commands += ' && bash ~/Projects/HomeManagement.Devices.Analytics/llm/setup-llm.sh'
}

Invoke-Checked { ssh -t $Target $commands }

Read-Host 'Press Enter to exit'
