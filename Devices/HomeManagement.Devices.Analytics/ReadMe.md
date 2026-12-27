# HomeManagement.Devices.Analytics

A .NET device that keeps the history of every device on the broker and writes a daily report of the last 24 hours with an analysis and a forecast.
It works offline: the analysis is written by a language model that the module runs itself on the NPU of the hub's RK3588, through the [RKLLM runtime](https://github.com/airockchip/rknn-llm).
Like any device, it only knows the broker, and the hub only knows its actions.
The module never sends anything anywhere: it only offers values, and workflows decide what to do with them, e.g. send the report to Telegram.

| Action | Type | Key | Value |
| --- | --- | --- | --- |
| Report | Get | `report` | The latest report, the text the model wrote |
| Regenerate Report | Post | `report/regenerate` | Writes the latest report again, e.g. after a bad one or a changed setting |
| STATUS | Get | `status` | `{"generating":false,"lastReportEndUtc":"2026-12-01T06:00:00Z","model":"~/rkllm/model.rkllm","lastAiResult":"ok"}` |
| History | Get | `history` | `{"fromUtc":"…","toUtc":"…","resolutionSeconds":3600,"readings":[{"deviceId":"fridge","device":"Fridge","reading":"temperature","name":"Temperature","unit":"°C","average":4.2,"min":3.6,"minAtUtc":"…","max":9.1,"maxAtUtc":"…","points":[…]}]}` |
| History Week, History Month, History Half Year | Get | `history/week`, `history/month`, `history/half-year` | The same for the last 7, 30 and 180 days, with points of 2 hours, 8 hours and a day |

## How it works

1. A second MQTT client, `analytics-module-recorder`, reads the twins, statuses and telemetry of all devices, like the hub does.
2. Numbers in telemetry, also inside JSON such as `solar1.power`, are kept as 5-minute minimum, maximum and average.
   Short texts and true/false values, such as a lamp's `status`, are kept when they change.
   Event actions, such as Frigate detections, are kept as they come, and so are online and offline changes.
   The `info` heartbeat and ids, links and settings are not kept.
   A device deleted on the hub is forgotten: its cleared twin removes its name and presence, also after a start when the twin is no longer on the broker.
   Its readings stay in the history until they are too old, but not in the report.
   Readings are written to SQLite once a minute, in `~/.local/share/HomeManagement.Analytics/analytics.db`, and kept for 180 days.
3. Every day at `Analytics:ReportTime`, 04:00 by default, the module computes the facts of the last 24 hours: average, minimum and maximum of each reading, the energy of power readings, how the 24 hours compare with the same 24 hours of the 7 days before, peaks and drops far from the usual, events, state durations and offline devices.
   The minimum and the maximum are single readings, never averages, and their times are exact to 5 minutes.
   An unusual peak or drop is found by comparing the highest and the lowest reading of an hour with those of the same hour of the earlier days, because an hourly average hides a voltage drop of a few seconds.
   A power peak must also be above every peak of the earlier days, because appliances run at another hour every day.
   Earlier periods with less than half the data of the reported one, e.g. the one the module was installed in, are left out of the comparison.
   A reading with data for less than a quarter of the 24 hours, e.g. from a device that was offline most of the day, is not called unusual and gets no forecast, because a few minutes say nothing about the day.
   It forecasts the next 24 hours of temperatures with Holt's linear trend method; power and motion follow the sun and the people, so they get no forecast.
   The numbers are computed in code, because a small model gets arithmetic wrong.
   After a start that missed the report time, the missed report is written right away.
4. The model writes the report in parts and gets one fact at a time, as a line of text (`FactsText`): each unusual reading or event, each temperature with its forecast, the grid voltage, each energy, and the offline devices, in that order.
   A model of about a billion parameters mixes up several facts: on 23 December 2026 it left out the outdoor temperature, did not say that the other one was indoors, and listed a lamp that was away for some hours with the devices that were offline the whole time.
   The instructions do not mention the owner of the home, because the model then wrote that the owner reported the fact.
   The facts of one device stay together, where its first one is, e.g. both powers of Bluetti when one of them is unusual.
   With one fact in a request there is nothing to mix it with, and the instructions name the device and ask only for what the fact has.
   On a quiet day without such facts, e.g. when only states changed, it gets all the facts at once.
   The lowest and the highest value come in the order they happened, with their dates, because the 24 hours span two days and the model tells them in the order it reads them.
   Every number has its unit and every value its label, e.g. `the highest was 98.8%`, because a small model takes a bare number for whatever it is asked about; given raw JSON, it read the outdoor humidity of 98.8 as a temperature of 98.8 °C.
   Every fact is written in full sentences, because the model often copies a fact instead of writing its own text, and then it still reads well.
   The instructions name the offline devices too, because without that it wrote that the entire system was offline.
   Names from JSON are in words, e.g. `DC input power` for `dcInputPower`, because the model drops the others and then two energies of one device look like one.
   Only an unusual reading is compared with the 24 hours before and the usual value.
   The lines are in English, which small models read best; the model writes in the language of `Analytics:Culture`.
   The facts are rounded to the precision of a sensor; technical readings (`Analytics:ReportExcludedProperties`), states that lasted less than 5 minutes and devices offline for less than a minute are left out, and so are readings that did not change in the 24 hours, unless that is unusual.
5. The model's answers, a line each, are the report as they are written: no title, no units or facts are added, and nothing is parsed, cleaned or shortened.
   When the model is off there is no report; the history is still recorded.
   A part is a sentence or two, so an answer that reaches `Llm:MaxOutputTokens` is a model repeating itself: it is never in a report, and the model is asked once more with `Llm:RetryFrequencyPenalty`.
   The facts and the answers are in the log of the service.
   When a part fails, e.g. the model does not answer in time or repeats itself again, there is no report either: STATUS has the error in `lastAiResult`, and the module tries again in 15 minutes.
6. The report becomes the value of the Report action.
   **Regenerate Report** writes the report of the same 24 hours again.
   The command answers right away and the model writes in the background: STATUS shows `generating`, then the result in `lastAiResult`.
   The current report is kept until the new one is ready, also when the model fails.
   With `Llm:TopK` 1 the same facts and settings give the same text, so a new text needs a changed setting or a new version of the module.

The facts the model gets, one per request, look like this:

```text
Frigate Detection was unusual. Frigate Detection happened 28 times, most of them after 14:00. The usual number is 0 a day. The most frequent values were camera garden (28 times), label person (28 times).
The highest Outdoor Temperature And Humidity temperature was 7.08 °C at 20:00 on 6 December, and the lowest was -16.3 °C at 03:45 on 7 December, with an average of -13.5 °C. The forecast for the next 24 hours is from -10.1 °C to 2.23 °C, with an average of -6.98 °C.
The lowest Power Detector voltage was 187 V at 18:40 on 6 December, and the highest was 246 V at 03:15 on 7 December, with an average of 228 V.
The energy of Bluetti AC output power was 0.26 kWh. The lowest Bluetti AC output power was 0 W at 04:30 on 6 December, and the highest was 31 W at 18:50 on 6 December, with an average of 11.6 W.
Dehumidifier was offline for 3 h 10 min in 1 outage and online the rest of the time.
Fridge and Boiler were offline for all 24 hours.
```

## History

The History actions publish every numeric reading of the last day, week, month and half a year, with the average, minimum and maximum of every point, counted in `Analytics:TimeZoneId`.
The minimum and maximum are single readings, and the ones of the whole period have their time, exact to 5 minutes.
A snapshot is rebuilt after a sixth of the length of its points, e.g. every 10 minutes for the day and every 4 hours for the half a year, and, like any Get action, the hub keeps the last value.
The hub shows them as charts on its History page, and its MCP tool `GetDeviceHistory` picks the readings of one device from the last day, so AI agents can answer questions such as how cold it was last night.
The hub never opens the database of the module and never has to ask it.
Readings are written once a minute, so the latest minute is not in it yet.

The day is read from the 5-minute readings, the longer periods from hourly ones, which the recorder keeps next to them, because half a year of 5-minute readings is millions of rows.
The first start after the update to this version fills the hourly readings from the history recorded so far.

## Telegram

A workflow on the hub sends the report, like any other device value:

- Trigger: **Time of day** when you wake up, e.g. 07:00; any time after 04:15 works, because the report is written at `Analytics:ReportTime` and the model takes a few minutes.
- Step 1: **Run device action** **Analytics › Report**, which returns the latest report.
- Step 2: **Notify** with the message `{LastStep.Message}`; the report has no title or date unless the model writes one, so add them to the message if wanted.

The first report comes the morning after the module was installed.
The comparison with earlier days, unusual values and the forecast need at least 3 days.

## Settings

`appsettings.json`, or `appsettings.Development.json`, which is not committed and which `deploy.ps1` deploys instead when it exists:

- `Analytics:ReportTime`: local time the report of the last 24 hours is written, in `Analytics:TimeZoneId`, `04:00` by default.
  That is early enough for a morning notification at any time, and the clocks change at 03:00, so 04:00 happens exactly once every day, in winter and in summer.
- `Analytics:Culture`: language the model is asked to write in, `en-US` by default.
  `uk-UA` works too, but small models write poor Ukrainian, so the analysis is clearer in English.
- `Analytics:BaselineDays`: how many earlier days a day is compared with, 7 by default.
- `Analytics:RetentionDays`: how long the history is kept, 180 days by default.
- `Analytics:ExcludedKeys` and `Analytics:ExcludedProperties`: telemetry keys and JSON properties that are not kept.
- `Analytics:ReportExcludedProperties`: readings that are kept for the history but left out of the report, `solar1.power`, `solar2.power` (`dcInputPower` is their sum), `solar1.voltage`, `solar2.voltage`, `acOutputVoltage`, `current`, `energy` (a total that only grows; the report has the energy of the day from the power) and `timeRemainingSeconds` by default; a name matches the end of a JSON path, so `current` also leaves out `acInputCurrent`.
- `Llm:Provider`: `Rkllm`, the model on the NPU, or `OpenAI`, any OpenAI-compatible server at `Llm:Endpoint` with `Llm:Model`, e.g. Ollama on a PC for a test.
- `Llm:ModelPath` and `Llm:RuntimeLibrary`: `~/rkllm/model.rkllm` and `~/rkllm/librkllmrt.so`, which `llm/setup-llm.sh` downloads.
- `Llm:MemoryReserveMb`: memory left for the rest of the board while the model is loaded, 300 MB by default.
- `Llm:HomeDescription`: what the model should know about the home, e.g. `Bluetti is a solar battery; the boiler heats water`.
- `Llm:Enabled`: `false` writes no reports and only records the history.
- `Llm:MaxOutputTokens`: the longest answer about one part of the report, 300 tokens; an answer that reaches it is not a report.
- `Llm:RetryFrequencyPenalty`: the frequency penalty of the second attempt after such an answer, 0.3 by default.
- `Llm:TopK`, `Llm:TopP`, `Llm:Temperature`, `Llm:RepeatPenalty`, `Llm:PresencePenalty`, `Llm:FrequencyPenalty`: the sampling, see below.

### Sampling

The defaults were chosen for Qwen3.5-0.8B in December 2026 by writing 36 reports per setting from the facts of three days with llama.cpp and checking each one for invented numbers, numbers of another device or place, repeated sentences and how many key facts it mentions.
That was measured with all the key facts in one request; one fact per request was not measured:

- `TopK` 1, i.e. always the most likely token, copies the numbers most faithfully and attaches them to the right device.
- `PresencePenalty` 0.5 keeps it from repeating a sentence until the output limit; without it about one report in five did.
  It does not always: the penalty is the same however often a token was written, so it cannot end a loop whose words were all written before, as happened on 22 December 2026.
- `FrequencyPenalty` grows with every repetition, which can end such a loop, but it also grows for the digits of the numbers to copy, so only the second attempt uses it.
  Its value of 0.3 was not measured with the model.
- `RepeatPenalty` and a `PresencePenalty` of 1 or more also make the model avoid the numbers it should copy, so it invents others; the earlier `RepeatPenalty` 1.1 did that.
- A higher temperature with Qwen's recommended `PresencePenalty` 1.5 invented numbers in most reports.

About three reports in four had no mistake the check finds; the rest mostly add numbers up or attach a value to the wrong reading, which is the limit of a model this size.
LFM2.5-1.2B Instruct and Thinking and DeepSeek-R1-Distill-Qwen-1.5B did worse: they invent more numbers, the thinking models take minutes on the NPU and need far more tokens, and DeepSeek writes Markdown lists.

## Language model on the NPU

The hub board, an Orange Pi 5 Pro, has 4 GB of RAM, and Frigate and the hub use about half of it.
So the module loads the model only to write a report and releases it right after, for each part of the report, a few minutes a day; there is no model server running all day.
It calls the RKLLM runtime 1.3.1 (`librkllmrt.so`) directly, with the structs of its `rkllm.h`; another runtime version needs them checked, because the structs change between versions.

`llm/setup-llm.sh` downloads into `~/rkllm`:

- the runtime 1.3.1 from [airockchip/rknn-llm](https://github.com/airockchip/rknn-llm/tree/release-v1.3.1/rkllm-runtime/Linux/librkllm_api/aarch64), checked with its SHA-256, replacing a runtime of another version;
- [Qwen3.5-0.8B](https://huggingface.co/Qengineering/Qwen3.5-0.8B-rk3588), w8a8, 1.3 GB, checked with its SHA-256, linked as `model.rkllm`.

Qwen3.5 was added in RKLLM 1.3.0, so a model converted for 1.2.x cannot load it, and a file converted for 1.3 does not load with runtime 1.2.x.
RKLLM 1.3 needs the NPU driver 0.9.8 or newer, which the vendor kernel of Armbian has; `setup-llm.sh` prints the driver version.

After that, no internet is needed.
The model takes about 1.3 GB while it is loaded, and its token embeddings are read from the file (`Llm:EmbedFlash`) to save memory.
Before loading it, the module checks that the free memory and swap are larger than the model file plus `Llm:MemoryReserveMb`; otherwise it writes no report and tries again in 15 minutes, so the kernel never has to kill Frigate.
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
