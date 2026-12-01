# HomeManagement.Devices.Analytics

A .NET device that keeps the history of every device on the broker and sends a daily report with an analysis and a forecast.
It works offline: the analysis is written by a language model that the module runs itself on the NPU of the hub's RK3588, through the [RKLLM runtime](https://github.com/airockchip/rknn-llm).
Like any device, it only knows the broker, and the hub only knows its actions.

| Action | Type | Key | Value |
| --- | --- | --- | --- |
| Daily Report | Event | `daily-report` | `{"id":"…","date":"2026-11-30","text":"📊 Звіт по дому за 30.11.2026…","isAiWritten":true}` |
| STATUS | Get | `status` | `{"generating":false,"lastReportDate":"2026-11-30","lastReportAiWritten":true,"lastReportPublished":true,"model":"~/rkllm/model.rkllm","lastAiResult":"ok"}` |
| Send Report | Post | `report/send` | Creates the report of yesterday now; it arrives as the Daily Report event. |

## How it works

1. A second MQTT client, `analytics-module-recorder`, reads the twins, statuses and telemetry of all devices, like the hub does.
2. Numbers in telemetry, also inside JSON such as `solar1.power`, are kept as 5-minute minimum, maximum and average.
   Short texts and true/false values, such as a lamp's `status`, are kept when they change.
   Event actions, such as Frigate detections, are kept as they come, and so are online and offline changes.
   The `info` heartbeat and ids, links and settings are not kept.
   Readings are written to SQLite once a minute, in `~/.local/share/HomeManagement.Analytics/analytics.db`, and kept for 180 days.
3. At 08:00 the module computes the facts of the previous day: average, minimum and maximum of each reading, the energy of power readings, how a day compares with the 7 days before it, hours far from the usual, events, state durations and offline devices.
   It forecasts the next day with Holt's linear trend method.
   The numbers are computed in code, because a small model gets arithmetic wrong.
4. The model explains the facts in a few sentences and gives recommendations.
   When it is off or does not answer, the report has the facts and says why there is no analysis.
5. The report is published as the Daily Report event.
   A report that could not be published, because the module was disconnected, is published when it reconnects.

A message looks like this:

```text
📊 Звіт по дому за 30.11.2026

День був холодним: надворі в середньому -3 °C. Холодильник о 14:00 нагрівся до 9 °C - перевірте дверцята. Сьогодні очікується близько -4 °C.

📋 Дані
Показники:
• ⚠ незвично; Fridge › temperature: сер. 4,21, мін 3,65 о 15:30, макс 9,05 о 14:00; напередодні 4,01; зазвичай 4; о 14:00 9 замість ~4; прогноз на 01.12: 4,15 (3,77…5,06)
• Bluetti › solar1.power: сер. 121, мін 0 о 00:00, макс 570 о 12:00; зазвичай 95,5; тренд +6,37/день; енергія 2,9 кВт·год; прогноз на 01.12: 127 (28,6…494)
Події:
• ⚠ незвично; Frigate › Detection: 25; зазвичай 5,29/день; найбільше о 22:00; camera=garden ×25, label=person ×15, label=cat ×10
Пристрої офлайн:
• Fridge: офлайн 1 год 10 хв, відключень 1
```

## Telegram

The module does not send messages itself; a workflow does, like for any other device.
Create a workflow on the hub:

- Trigger: **Analytics › Daily Report**, the event.
- Step: **Notify** with the message `{Trigger.Result.text}`.

The first report comes the morning after the first full day of history.
The comparison with earlier days, unusual values and the forecast need at least 3 days.
**Send Report** on the Devices page sends the report of yesterday right away.

## Settings

`appsettings.json`, or `appsettings.Development.json`, which is not committed and which `deploy.ps1` deploys instead when it exists:

- `Analytics:ReportTime`: local time of the report, `08:00` by default, in `Analytics:TimeZoneId`.
- `Analytics:Culture`: language of the report, `uk-UA` or `en-US`.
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
It calls the RKLLM runtime 1.2.3 (`librkllmrt.so`) directly, with the structs of its `rkllm.h`.

`llm/setup-llm.sh` downloads into `~/rkllm`:

- the runtime from [airockchip/rknn-llm](https://github.com/airockchip/rknn-llm/tree/release-v1.2.3/rkllm-runtime/Linux/librkllm_api/aarch64);
- [Qwen3-1.7B for RKLLM 1.2.3](https://huggingface.co/GatekeeperZA/Qwen3-1.7B-RKLLM-v1.2.3), 2.4 GB, checked with its SHA-256, linked as `model.rkllm`.

After that, no internet is needed.
The model takes about 2 GB while it is loaded, and its token embeddings are read from the file (`Llm:EmbedFlash`) to save memory.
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

The default target is the hub, `orangepi@home-management.local`, which also runs the broker at `mqtt://localhost:1883`.
`install.sh` swaps the folders and writes the `home-management-analytics` systemd unit; the history database is kept.

```bash
systemctl status home-management-analytics
journalctl -u home-management-analytics -f
```

## Tests

```powershell
dotnet test --project ..\HomeManagement.Devices.Analytics.Tests
```
