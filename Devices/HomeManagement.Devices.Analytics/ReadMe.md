# HomeManagement.Devices.Analytics

A .NET device that keeps the history of every device on the broker and writes a daily report of the last 24 hours with an analysis and a forecast.
It works offline: the analysis is written by a language model that the module runs itself on the NPU of the hub's RK3588, through the [RKLLM runtime](https://github.com/airockchip/rknn-llm).
Like any device, it only knows the broker, and the hub only knows its actions.
The module never sends anything anywhere: it only offers values, and workflows decide what to do with them, e.g. send the report to Telegram.

| Action | Type | Key | Value |
| --- | --- | --- | --- |
| Report | Get | `report` | The latest report as text, e.g. `📊 Home report, 30.11 08:00 – 01.12 08:00…` |
| STATUS | Get | `status` | `{"generating":false,"lastReportEndUtc":"2026-12-01T06:00:00Z","lastReportAiWritten":true,"model":"~/rkllm/model.rkllm","lastAiResult":"ok"}` |
| History | Get | `history` | `{"fromUtc":"…","toUtc":"…","resolutionSeconds":3600,"readings":[{"deviceId":"fridge","device":"Fridge","reading":"temperature","name":"Temperature","average":4.2,"min":3.6,"max":9.1,"points":[…]}]}` |

## How it works

1. A second MQTT client, `analytics-module-recorder`, reads the twins, statuses and telemetry of all devices, like the hub does.
2. Numbers in telemetry, also inside JSON such as `solar1.power`, are kept as 5-minute minimum, maximum and average.
   Short texts and true/false values, such as a lamp's `status`, are kept when they change.
   Event actions, such as Frigate detections, are kept as they come, and so are online and offline changes.
   The `info` heartbeat and ids, links and settings are not kept.
   Readings are written to SQLite once a minute, in `~/.local/share/HomeManagement.Analytics/analytics.db`, and kept for 180 days.
3. Every day at `Analytics:ReportTime`, 08:00 by default, the module computes the facts of the last 24 hours: average, minimum and maximum of each reading, the energy of power readings, how the 24 hours compare with the same 24 hours of the 7 days before, hours far from the usual, events, state durations and offline devices.
   Earlier periods with less than half the data of the reported one, e.g. the one the module was installed in, are left out of the comparison.
   It forecasts the next 24 hours with Holt's linear trend method.
   The numbers are computed in code, because a small model gets arithmetic wrong.
   After a start that missed the report time, the missed report is written right away.
4. The model explains the facts in a few sentences and gives recommendations.
   When it is off or does not answer, the report has the facts and says why there is no analysis.
5. The report becomes the value of the Report action.

A report looks like this:

```text
📊 Home report, 30.11 08:00 – 01.12 08:00

The fridge warmed up to 9 °C at 14:00, much more than usual; check its door. Outside it was -2 °C on average and it gets colder by about 0.5 °C a day.

📋 Data
Readings:
• ⚠ unusual; Fridge › temperature: avg 4.31, min 3.65 at 15:30, max 9.05 at 14:00; previous 24 h 4.01; usual 4; at 14:00 9 instead of ~4; forecast for the next 24 h: 4.21 (3.82…5.1)
• Bluetti › solar1.power: avg 181, min 0 at 08:00, max 570 at 12:00; usual 95.5; trend +11.4/day; energy 2.9 kWh; forecast for the next 24 h: 167 (60.3…525)
Events:
• ⚠ unusual; Frigate › Detection: 25; usually 5.29/day; most at 22:00; camera=garden ×25, label=person ×15, label=cat ×10
Offline devices:
• LiveCamera: offline the whole time
```

## History for AI agents

The History action publishes every numeric reading of the last day, in hourly points with their average, minimum and maximum, counted in `Analytics:TimeZoneId`.
It is rebuilt every 10 minutes and, like any Get action, the hub keeps the last value.
The MCP tool `GetDeviceHistory` of the hub picks the readings of one device from it, so AI agents can answer questions such as how cold it was last night.
The hub never opens the database of the module and never has to ask it.
Readings are written once a minute, so the latest minute is not in it yet.

## Telegram

A workflow on the hub sends the report, like any other device value:

- Trigger: **Time of day**, after 08:05, a few minutes after `Analytics:ReportTime`, because the model takes about a minute.
- Step 1: **Run device action** **Analytics › Report**, which returns the latest report.
- Step 2: **Notify** with the message `{LastStep.Message}`.

The first report comes the morning after the module was installed.
The comparison with earlier days, unusual values and the forecast need at least 3 days.

## Settings

`appsettings.json`, or `appsettings.Development.json`, which is not committed and which `deploy.ps1` deploys instead when it exists:

- `Analytics:ReportTime`: local time the report of the last 24 hours is written, `08:00` by default, in `Analytics:TimeZoneId`.
- `Analytics:Culture`: language of the report, `en-US` by default.
  `uk-UA` works too, but small models write poor Ukrainian, so the analysis is clearer in English.
- `Analytics:BaselineDays`: how many earlier days a day is compared with, 7 by default.
- `Analytics:RetentionDays`: how long the history is kept, 180 days by default.
- `Analytics:ExcludedKeys` and `Analytics:ExcludedProperties`: telemetry keys and JSON properties that are not kept.
- `Llm:Provider`: `Rkllm`, the model on the NPU, or `OpenAI`, any OpenAI-compatible server at `Llm:Endpoint` with `Llm:Model`, e.g. Ollama on a PC for a test.
- `Llm:ModelPath` and `Llm:RuntimeLibrary`: `~/rkllm/model.rkllm` and `~/rkllm/librkllmrt.so`, which `llm/setup-llm.sh` downloads.
- `Llm:MemoryReserveMb`: memory left for the rest of the board while the model is loaded, 300 MB by default.
- `Llm:HomeDescription`: what the model should know about the home, e.g. `Bluetti is a solar battery; the boiler heats water`.
- `Llm:Enabled`: `false` sends the facts only.

## Language model on the NPU

The hub board, an Orange Pi 5 Pro, has 4 GB of RAM, and Frigate and the hub use about half of it.
So the module loads the model only to write a report and releases it right after, a few minutes a day; there is no model server running all day.
It calls the RKLLM runtime 1.3.1 (`librkllmrt.so`) directly, with the structs of its `rkllm.h`; another runtime version needs them checked, because the structs change between versions.

`llm/setup-llm.sh` downloads into `~/rkllm`:

- the runtime 1.3.1 from [airockchip/rknn-llm](https://github.com/airockchip/rknn-llm/tree/release-v1.3.1/rkllm-runtime/Linux/librkllm_api/aarch64), checked with its SHA-256, replacing a runtime of another version;
- [Qwen3.5-0.8B](https://huggingface.co/Qengineering/Qwen3.5-0.8B-rk3588), w8a8, 1.3 GB, checked with its SHA-256, linked as `model.rkllm`.

Qwen3.5 was added in RKLLM 1.3.0, so a model converted for 1.2.x cannot load it, and a file converted for 1.3 does not load with runtime 1.2.x.
RKLLM 1.3 needs the NPU driver 0.9.8 or newer, which the vendor kernel of Armbian has; `setup-llm.sh` prints the driver version.

After that, no internet is needed.
The model takes about 1.3 GB while it is loaded, and its token embeddings are read from the file (`Llm:EmbedFlash`) to save memory.
Before loading it, the module checks that the free memory and swap are larger than the model file plus `Llm:MemoryReserveMb`; otherwise the report has the facts only, so the kernel never has to kill Frigate.
The chat template is stored in the model, and thinking is off.
Frigate's detector uses the NPU too; for the few minutes of the report, detection may be a bit slower.

A crash of the native runtime would end the service, and systemd restarts it.
The module then skips the model once, so a broken model cannot make it restart again and again; the report says so.

Another model of the same runtime version only needs another link:

```bash
ln -sfn ~/rkllm/Other-model-rk3588.rkllm ~/rkllm/model.rkllm
```

## Deploy

Run from this folder.
The first time, add `-Llm` to download the runtime and the model:

```powershell
.\deploy.ps1 -Llm
```

Later deploys only replace the device:

```powershell
.\deploy.ps1
```

The default target is the hub, `vladislav@home-management.local`, which also runs the broker at `mqtt://localhost:1883`.
`install.sh` swaps the folders and writes the `home-management-analytics` systemd unit; the history database is kept.

```bash
systemctl status home-management-analytics
journalctl -u home-management-analytics -f
```

## Tests

```powershell
dotnet test --project ..\HomeManagement.Devices.Analytics.Tests
```
