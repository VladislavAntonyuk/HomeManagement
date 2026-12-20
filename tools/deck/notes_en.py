# English speaker notes for the conference deck, keyed by slide title.
# translate_notes.py puts them in place of the Ukrainian notes.
# A title used on several slides maps to a list, one note per slide, in slide order.
# Markup: "\n" is a line break, {i}...{/i} is italic, {b}...{/b} is bold.

QUESTIONS = "Time for questions on this topic."

NOTES_EN = {
    "Home Management": (
        "Today we will spend the whole day in one house. "
        "Home Management is my home hub: it runs on an Orange Pi, collects data from sensors, controls the light and the pump, watches the cameras and writes to Telegram when something is wrong. "
        "There is no cloud in it at all, everything lives at home. "
        "And every topic today is one part of it: from the firmware in a microcontroller to the mobile app and an AI agent."
    ),
    "Home Management in action": (
        "Before we talk about code, here is how it looks at home. "
        "On the left is the live hub: the devices page, where you see who is online, and the status of the power detector with the mains voltage. "
        "Then workflows: each one combines triggers and steps, for example an unstable voltage detector that sends a notification to ntfy. "
        "And the main screen: how many devices are online, widgets with Bluetti and temperature sensor readings, and the state of the board itself: CPU, memory, temperatures, disks and network. "
        "On the right is the hardware. "
        "The Orange Pi 5 Pro is the hub itself: it runs .NET 11, Frigate for the cameras and the NPU, which runs a local model for the reports. "
        "And the small ESP32-C6 at the bottom is the bridge to the Bluetti power station over Bluetooth. "
        "Everything you will see next is a part of this very system."
    ),
    "The house we will walk through": (
        "Here is the plan of the house. "
        "On the left are the devices: Arduino boards ESP8266 and ESP32-C6, a Pico W on nanoFramework, an Orange Pi with a .NET agent, and the cameras. "
        "All of them talk only to the Mosquitto broker over MQTT v5. "
        "In the middle is the hub on .NET 11, and on the right is what we use to control the house: the app, the web and AI agents. "
        "Each of them enters its own part of the hub: the REST API, Blazor and the MCP server. "
        "Telegram and ntfy only receive notifications, so there is one arrow to them. "
        "Under the hub is the SQLite database on EF Core, and at the bottom left is the development strip, because the house also has to be built. "
        "You will see this map a few more times: each time the room we are entering will be highlighted."
    ),
    "Today at .NET Conf 2026 Ukraine": (
        "Here is the route. "
        "First the foundation: what is new in .NET 11 and how it already works in the hub. "
        "Then we go down to the basement, to the hardware, where you can also write C#. "
        "From there we go up to the screens: a MAUI app that runs even on Linux. "
        "Then Aspire 17 will start the whole house on one laptop, and then the heart of the house, our own IoT hub on MQTT v5. "
        "Then we will see how AI comes into the house, what to do when a database migration breaks in the middle of the night, and how we build all of this with Claude Code."
    ),
    "What's new in .NET 11": (
        "Let's start with the foundation. "
        "The hub, the device library and the agent on the Orange Pi are already on .NET 11, so the easiest way to talk about the release is with live code."
    ),
    "01 - .NET 11 runs the whole house": (
        "The hub with its database and the .NET devices are highlighted: all of this is already on .NET 11. "
        "I won't retell the release notes. "
        "I'll show what we got just by changing the target framework, and what we changed in the code to use the new things."
    ),
    ".NET 11 at a glance": (
        "The release from a bird's eye view, in six parts. "
        "The runtime got Runtime Async. "
        "The libraries got a proper API for processes and LeftJoin in LINQ. "
        "C# 15 brought union and closed. "
        "ASP.NET Core 11 brings OpenAPI 3.2 and an MCP server template, Blazor 11 pauses hidden tabs, and EF Core generates cleaner SQL. "
        "The yellow labels show where exactly this is already in our project. "
        "Next we will go through each one: what it was, what it is now, and why."
    ),
    "Runtime Async - what changes": (
        "I'll start with the deepest change. "
        "At the top left is an ordinary async method, the kind we write every day. "
        "But up to and including .NET 10, the runtime knew nothing about async. "
        "The compiler rewrote every such method into a hidden struct: the state field remembers which await we stopped at, and MoveNext holds the pieces of code before and after each await. "
        "That is what you see at the bottom, only simplified. "
        "In .NET 11 CoreCLR itself took over this work. "
        "The method is compiled as written, and the runtime saves the frame when it has to wait, and resumes it when the result is ready. "
        "Your code does not change at all. "
        "The base library is already built this way, and for your own projects one line in the csproj is enough."
    ),
    "Runtime Async - measured": (
        "I measured it with BenchmarkDotNet. "
        "On the left is the whole benchmark: three scenarios, each with a chain of one and of twenty nested async calls. "
        "The same code runs on .NET 10, on .NET 11 and on .NET 11 with runtime-async=on. "
        "We return 42, because .NET caches completed Tasks for small numbers, and they would hide the allocations. "
        "The first row: the result is already there, nothing waits. "
        "Here runtime async is four times faster and allocates no memory at all. "
        "Because the compiler prepares a state machine at every level and creates a Task with the result, 72 bytes per level, so at twenty levels it is one and a half kilobytes. "
        "With runtime async such a call goes like an ordinary synchronous one: the value is simply returned up, and there is no Task between the methods. "
        "The second row: the method waits for a reply, the way the hub waits for a device. "
        "With one method runtime async is faster, 81 nanoseconds instead of 139, because the continuation is just resuming the saved frame, without going through the boxed state machine. "
        "But here it uses 72 bytes more memory: the runtime saves the frame as a separate object and pays once more at the boundary with the ordinary Task that TaskCompletionSource returns. "
        "At twenty levels this fixed cost dissolves. "
        "Each level costs less than the compiler's state machine, so memory is 30 percent lower, and it is almost five times faster: 371 nanoseconds instead of 1789. "
        "So runtime async pays off exactly in long chains, and in the hub the chain from the button to the device is long. "
        "The third row: the thread pool. The method hands the work to another thread and continues there. "
        "Here the gain is smaller, twice as fast at one level, because much of the time is the thread switch itself, and runtime async does not remove it. "
        "At twenty levels it is more visible again, 2.6 times, because the rest of the chain resumes more cheaply. "
        "And the middle column: .NET 11 without the flag allocates as much as .NET 10, but it is already a bit faster. "
        "So a plain upgrade also gives a gain, and the flag adds the main part. "
        "In our project it is already on in the hub, DeviceSdk and the device agent, and we did not change the code."
    ),
    "Process API - hub and camera agent": (
        "The Process API. "
        "The hub has a page where you can run a command, for example uptime -p, and see the output. "
        "On the left is how you did it properly before .NET 11: to read both stdout and stderr you had to subscribe to two events, collect the text line by line and start reading both streams. "
        "If you read only one, the process can hang on the full buffer of the other. "
        "And after a timeout WaitForExitAsync simply stops waiting, while the process keeps running. "
        "This is a sketch, but this is exactly what the safe version looks like. "
        "And a reboot through Process.Start returned a Process that nobody disposed. "
        "On the right is the real hub code on .NET 11, for the same command. "
        "RunAndCaptureTextAsync starts the process in one call, reads both streams at the same time and waits for it to exit. "
        "If you cancel the token, the process is killed and the method throws OperationCanceledException: I checked that. "
        "StartAndForget starts the process, releases its handle right away and returns the process id. "
        "Exactly what you need for reboot and poweroff. "
        "The same API also works in the agent with the camera on the Orange Pi."
    ),
    "C# 15 at a glance": (
        "C# 15 in five lines, and all the examples are from our domain. "
        "with in a collection expression passes a comparer: a set of device ids that ignores case. "
        "union and closed are the main additions, we will come back to them in a moment. "
        "There are also indexers in extension blocks, and labels for break and continue, to leave a nested loop without flags."
    ),
    "Unions - the problem": (
        "Now union, and let's start with the problem. "
        "A union in C# 15 is a value that is always exactly one of the listed types, and the compiler knows all of them. "
        "Why you need it is easiest to see in our code. "
        "When you run a device action, the result used to be one record: a bool and a string. "
        "The device is offline? false and a text. "
        "The device replied with an error? Also false and another text. "
        "For the code these two cases are the same, so the API returned 502 for both, and the app could not say 'the device is off' instead of 'something broke'. "
        "And if tomorrow there is a new reason, for example a timeout, it will be just one more string, and nobody in the code will notice."
    ),
    "Unions - one type per outcome": (
        "How it is now. "
        "Each outcome is a separate small record, and each has only its own data: a success has the output, offline has only the device name. "
        "You cannot accidentally read the output where there is none. "
        "union DeviceActionResult says: the result is always exactly one of these four. "
        "No common base class is needed, and return new ActionDeviceOffline converts to the union by itself. "
        "On the right is one switch in DeviceService: offline gives 503, an error on the device gives 502, and there is no default branch. "
        "And here is the main point. "
        "At the bottom I add a new case, ActionTimedOut. "
        "The build immediately says that the switch is not exhaustive, and names the missing case. "
        "With a bool and a string, a timeout would silently become one more 502, and with a base class it would silently fall into default."
    ),
    "C# 15 - closed hierarchies": (
        "The second addition is the closed modifier: a class can be inherited only within this assembly, so the compiler knows all the derived types. "
        "On the left is how the workflow triggers used to be: one class for all types and twenty nullable columns, of which two or three are filled for each type. "
        "And a switch on the enum always needed a default branch. "
        "On the right is how it is now: a closed family of four triggers, and each has only its own fields. "
        "In the database it is still one table, EF Core writes the type to the TriggerType column and creates the right class by itself. "
        "The switch is exhaustive without a default branch. "
        "And the difference from union is simple: a union combines existing types, closed describes its own family with a shared base."
    ),
    "Blazor 11 - hidden tabs pause": (
        "Now Blazor, and here it is easier to show than to tell. "
        "The hub is Blazor Server: each open tab keeps its own circuit on the server, that is, the page state in memory. "
        "On a small board memory is expensive. "
        "Blazor 11 has AddAutoPause: if a tab is hidden for two minutes, the server pauses the circuit and frees the memory. "
        "In the video I open a device's details and switch to another tab. "
        "The two minutes of waiting are cut out. "
        "When I come back, a new circuit is created, and only what is marked [PersistentState] is restored. "
        "We marked the open cards and the search that way, so the device details are still open. "
        "Without this attribute the page would return to its initial state. "
        "I checked both variants on a test hub."
    ),
    "ASP.NET Core 11 in the hub": (
        "What is new in ASP.NET Core 11 itself, and where it touches the hub. "
        "Union types from C# 15 now work in JSON request and response bodies, and OpenAPI describes them as anyOf. "
        "So we will be able to return our DeviceActionResult from the API as is. "
        "Async validation: attributes and models that are validated asynchronously, for example whether a device name is already taken in the database, and EditForm in Blazor waits for them. "
        "The ShortCircuit attribute skips the rest of the middleware after routing, handy for health checks. "
        "OpenAPI 3.2 is now the default, with the QUERY method and schemas for files. "
        "Zstandard compression: the compression middleware still has to be added, AddResponseCompression and UseResponseCompression. "
        "But after that there is nothing to configure: I checked, a browser that asks for zstd, br and gzip gets exactly zstd. "
        "Without the middleware there is no compression at all. "
        "And the MCP server template is now in the SDK itself: dotnet new mcpserver. "
        "Our /mcp endpoint is built on the same package, it is the sixth topic. "
        "The colored labels at the bottom say it honestly: what is already in the hub, what comes next, and what we don't use yet."
    ),
    "LINQ and EF Core 11": (
        "LINQ finally has LeftJoin and FullJoin, and without a selector they return a tuple that you can deconstruct right in foreach. "
        "This is a sketch of a report for the hub: all devices together with their last value, even if a device is still silent. "
        "EF Core 11 translates these operators to SQL: FullJoin becomes FULL JOIN, and MaxBy and MinBy return the whole entity in one query. "
        "It also removes unnecessary JOINs and CASTs. "
        "And for SQLite, which the hub runs on, string.Join with OrderBy now runs in the database through group_concat with ORDER BY, not in memory."
    ),
    "EF Core 11 - complex types and migrations": (
        "Two EF Core 11 additions that we already use. "
        "The first is complex types. "
        "The time in a workflow trigger, TimePoint, is a complex type for us: three columns without a separate table. "
        "On the left is how it was before EF Core 11: a separate ComplexProperty block for each such property. "
        "On the right is how the hub is configured now: the lambda x.From.Reference is enough. "
        "I checked: the columns are the same, no new migration was needed. "
        "And now you can also put keys and indexes on properties of complex types. "
        "The second is migrations. "
        "Look at the generated model snapshot: it now has a LastMigrationId property with the id of the last migration and a comment on what to do on a conflict. "
        "If two branches each added a migration, both change this line, and git shows a conflict right away, not a broken database after the deploy. "
        "And the database update command with the --add switch creates a migration and applies it right away. "
        "Broken migrations get their own topic, the seventh."
    ),
    "Questions: What's new in .NET 11": QUESTIONS,
    "Bringing C# to embedded devices": (
        "We go down to the hardware. "
        "I'll take one device from our house, a lamp, and show how it works, and then how to write the same device in C#."
    ),
    "02 - the devices side of the house": (
        "Now the left part of the map is highlighted. "
        "The hub knows nothing about what a device is written in: it only sees messages in the broker. "
        "So we write each device in whatever suits it best: full .NET on the Orange Pi, nanoFramework on the Pico W, and Arduino where nothing else works."
    ),
    "Devices on the workbench": (
        "This is how devices look while we build them: wires, a breadboard and a desk. "
        "On the left is the prototype of the chicken coop door, ChickenDoor. "
        "An ESP32-C6 board and two relays that switch the direction of a small geared motor: one opens, the other closes. "
        "On the right is a carbon monoxide detector. "
        "An ordinary NodeMCU on an ESP8266, a gas sensor module and a few resistors on a breadboard. "
        "The board reads the sensor's analog output on pin A0 and its digital threshold on D1. "
        "Both devices talk to the hub the same way as the lamp we are about to take apart: over MQTT, with their own actions and telemetry."
    ),
    "The lamp on the second floor": (
        "Here is the lamp by the door on the second floor. "
        "Three parts: an ESP8266 board with Wi-Fi, a relay and the lamp itself. "
        "The hub can do three things: turn it on, turn it off and ask for its state. "
        "Each command comes to the board over MQTT, and the board just changes the level on one pin or reads it. "
        "Right now it is written in Arduino, in C++. "
        "Let's see what is inside."
    ),
    "What is a pin": (
        "First, one word: pin. "
        "A pin is just a leg of the board, a metal contact you connect a wire to. "
        "Output: we set a voltage on it. "
        "HIGH is 3.3 volts, LOW is zero. "
        "That is how we control a relay, an LED or a buzzer. "
        "Input: we read what is on it right now, HIGH or LOW. "
        "That is how a button or a door sensor works. "
        "And an output pin can be read too: it tells you what we wrote to it. "
        "And power: 3V3 and ground, GND. "
        "For the lamp we need only one pin, D1."
    ),
    "The lamp - switch it and read it back": (
        "The lamp. "
        "Pin D1 of the board goes to the IN input of the relay, plus power and ground. "
        "And the relay contacts simply break the lamp's wire, like an ordinary switch. "
        "An important detail: our relay is active-low, that is, it turns on with a low level. "
        "So at startup we set HIGH right away, so that the lamp does not click. "
        "The lamp/on command writes LOW to the pin, and the lamp lights up. "
        "And we read the state with the same digitalRead: if the pin is LOW, the lamp is on. "
        "That is the whole logic: write the pin and read the pin."
    ),
    "The same in C# - .NET IoT on a Raspberry Pi": (
        "And now the same device in C#. "
        "If the board runs Linux, for example a Raspberry Pi or an Orange Pi, we take .NET IoT. "
        "GpioController opens the pin as an output, right away in HIGH, so that the lamp does not click. "
        "Write with Low turns the lamp on, Read reads the state back, Write with High turns it off. "
        "Exactly the same as digitalWrite and digitalRead. "
        "This is a sketch, but it compiles. "
        "And on the right is a real device on this API: a Raspberry Pi Zero in a wooden box with a relay. "
        "A phone sends a command over Bluetooth, and a .NET program switches the relay through the same GpioController."
    ),
    "The same in C# - nanoFramework": (
        "And if the board is small, a microcontroller like the Pico W in our fridge, we take nanoFramework. "
        "Look: GpioController, PinMode, PinValue are the same names, and the code is almost line for line the same. "
        "The difference is that there is no operating system here: the program must not exit, so Main at the end just sleeps forever. "
        "You flash and debug the board over USB right from Visual Studio. "
        "This sketch compiles too."
    ),
    "nanoFramework - the Fridge code": (
        "And here is a real device on nanoFramework: the fridge on a Raspberry Pi Pico W. "
        "We connect to Wi-Fi, wait for time sync, because without it we cannot validate the certificate, and connect to the broker over MQTT v5 with the last will 'offline'. "
        "Then once a minute an HTTPS request to Liebherr and a temperature publish. "
        "Our DeviceSdk library, which the .NET devices use, is not here: it is built on Hosting, DI and Silverback, and nanoFramework has none of them. "
        "So the protocol here is written by hand, on the same topics. "
        "The project itself is already SDK-style, so it builds with an ordinary dotnet build."
    ),
    "Why this runtime for this board": (
        "So why we have different platforms. "
        "The Orange Pi 5 Pro has Linux and 4 gigabytes: it runs the hub, Frigate and the .NET agent with a camera, that is, full .NET 11. "
        "The Raspberry Pi Zero 2 W is only a camera for us, there is none of our code on it. "
        "The ESP8266, like the lamp, the pump or the sensors, has about 80 kilobytes of memory, and nanoFramework does not support it, so it is Arduino there. "
        "The fridge on the Pico W needs only Wi-Fi and HTTPS, and that is convenient to write in C# on nanoFramework. "
        "And the bridge to the Bluetti on the ESP32-C6 stayed on Arduino, because nanoFramework cannot enlarge the Bluetooth packet that the key exchange needs. "
        "The devices are in place. "
        "Now let's go up from the basement to the other side of the map: to the app that controls all of this."
    ),
    "Questions: Bringing C# to embedded devices": QUESTIONS,
    ".NET MAUI Everywhere": (
        "From devices we move to people. "
        "The house is controlled from a phone, from a laptop, and in our case also from a Linux machine, so let's talk about MAUI 11 and how to bring it where it is not officially available."
    ),
    "03 - the clients side of the house": (
        "The right part of the map: the clients. "
        "The Home Management app is one MAUI project that runs on Android, iOS, macOS, Windows and Linux. "
        "It talks to the hub only through the REST API, and the contracts of this API are shared between the hub and the app."
    ),
    ".NET MAUI 11 at a glance": (
        "What is new in MAUI 11. "
        "The main thing is CoreCLR instead of Mono, and tests that dotnet test runs right on the device. "
        "XAML is now generated into C# at build time, which brings incremental Hot Reload, implicit namespaces and lazy resources. "
        "There is Material 3 on Android, passkeys, parameters in Shell routes and clustering on maps. "
        "And the most interesting part for us is the platform backends, more on them next."
    ),
    "CoreCLR replaces Mono": (
        "The biggest internal change since Xamarin.Forms. "
        "On the left is how it was: Android and iOS ran on Mono, and the hub and the agent on CoreCLR. "
        "Two different JITs, two different GCs and their own bugs in each. "
        "In MAUI 11 the phone runs on the same CoreCLR as the hub. "
        "What do we get from it? "
        "First: everything that comes to CoreCLR, JIT and GC optimizations, new runtime features, comes to the phone too, not only to the server. "
        "Second: the same behavior. "
        "No surprises that happen only on Mono: the Refit client that works in the hub works the same way on the phone. "
        "Native AOT stays an option for release builds. "
        "But you need a full regression run: reflection, interop and startup time can behave differently."
    ),
    "XAML in MAUI 11": (
        "The most visible XAML change in MAUI 11 is C# expressions right in the markup. "
        "On the left is the classic way, on the right are real lines from our app. "
        "Inverting a bool used to mean plugging in a converter, now it is an exclamation mark. "
        "The device status color was a separate converter class, now it is an extension property from C# 14, and in XAML only Status.Color is left. "
        "StringFormat was replaced by string interpolation, TargetNullValue by the double question mark operator, and the HubTemperature property, which existed only for the text, moved into the markup. "
        "Expressions work on top of the XAML-to-C# generation, which appeared in MAUI 10 and became the default in 11, so the compiler catches an error in an expression. "
        "Two details: if a name exists both on the page and in the model, we write {.Label}, and commands from the MVVM Toolkit stay an ordinary Binding."
    ),
    "Home Management client": (
        "Here is the app itself, and right away on Linux: Ubuntu, an ordinary GTK4 window, started from the net11.0-gtk folder. "
        "The Dashboard shows devices, workflows and the hub state, then the devices page with action buttons, the list of workflows and the settings, where the language can be switched to Ukrainian. "
        "It is the same project as on the phone: the same ViewModels, XAML and services, and the API contracts live in HomeManagement.Shared, so the hub and the app cannot drift apart. "
        "On the right are five platforms from one codebase, and yellow marks the one that MAUI does not officially support."
    ),
    "Where MAUI runs in .NET 11": (
        "Officially MAUI is, as before, Android, iOS, Mac Catalyst and Windows. "
        "In .NET 11 a platform can be added as a NuGet package, without touching MAUI itself, and in the dotnet/maui-labs repository Microsoft publishes experimental backends: macOS on AppKit, Linux on GTK4 and Windows on WPF. "
        "The Linux backend started as the community package Platform.Maui.Linux.Gtk4 by Jonathan Dick, and then moved to maui-labs as Microsoft.Maui.Platforms.Linux.Gtk4. "
        "Our app already runs on the Microsoft version. "
        "For production it is still a preview, for a home project it is just right."
    ),
    "MAUI on Linux - GTK4 backend": (
        "How it is wired in our project. "
        "On the left is the csproj: the net11.0 target without a platform, MauiActiveBackend set to gtk turns on the Platforms/Gtk folder, and the backend package. "
        "On Android and iOS this property is ignored, so the GTK code does not get there. "
        "On the right is the only place where Linux differs: a different host and its own Preferences under #if LINUX. "
        "The LINUX constant is added by the package itself. "
        "Everything else, ViewModels, Refit, XAML and routes, is shared. "
        "And now I'll show how it works live on Linux. "
        "The app is ready. "
        "But to see it working, you need the hub, the broker and at least one device. "
        "Starting them one by one is inconvenient, and this is where Aspire helps."
    ),
    "Questions: .NET MAUI Everywhere": QUESTIONS,
    "Aspire 17": (
        "The fourth topic: Aspire 17. "
        "We have seen the devices and the app separately, and now we will start the whole house on one laptop with one command."
    ),
    "04 - the whole house on one machine": (
        "Almost everything is highlighted on the map: the broker, the hub, the app, a test device and the development strip. "
        "This is exactly what our AppHost describes. "
        "On the Orange Pi the hub and the broker live as ordinary services, and on a laptop Aspire starts them together, with logs, tracing and the right startup order."
    ),
    "Aspire 17 at a glance": (
        "Aspire 17 came out in November, right after .NET 11. "
        "Of the whole release, three things matter for us. "
        "AddDotnetProject: a project is added just by the path to its csproj, without a ProjectReference and without a separate SDK for the AppHost. "
        "The new dashboard with a resource table, logs, traces and a terminals page. "
        "And aspire describe, which draws the resource graph in Mermaid."
    ),
    "The Home Management AppHost": (
        "Here is our whole AppHost. "
        "The Mosquitto broker from the Community Toolkit, with a volume for data. "
        "The hub gets a reference to the broker and waits until it starts. "
        "The app and the test device have WithExplicitStart: they show up in the dashboard, but start only when I press the button. "
        "So the daily run is the broker and the hub, and the rest on demand."
    ),
    "aspire run - the whole house on one machine": (
        "And now let's see how it looks live. "
        "One command, aspire run, and the dashboard shows the broker, the hub and the other resources, with logs, metrics and traces in one place."
    ),
    "Questions: Aspire 17": QUESTIONS,
    "Building Your Own IoT Hub with MQTT v5 and .NET": (
        "My name is Rostyslav Skrypnyk, I'm a Team Lead at DataArt.\n"
        "We have already seen how Aspire starts the whole house with one button. "
        "Now let's look at what travels between the devices and the hub. "
        "In essence, this is the heart of the house."
    ),
    "05 - the heart of the house": (
        "The map highlights the devices, the broker and the hub. "
        "The main idea of this section: the hub and the devices are connected not by code, but by an agreement, a set of MQTT topics. "
        "The devices know nothing about the hub, and the hub knows nothing about specific devices. "
        "Both know only the broker and these topics.\n"
        "If you have worked with Azure IoT Hub, you will recognize all the ideas: device twin, connection state, telemetry, direct methods. "
        "Only all of this runs at home on an Orange Pi and needs no internet."
    ),
    "Our own IoT Hub on MQTT v5": (
        "On the left are the devices: ESP, Raspberry Pi and the Frigate module, cameras that pretend to be one device. "
        "In the middle is the broker and the five topics everything runs on. "
        "On the right is the hub on .NET 11.\n"
        "Twin: who the device is and what it can do, its name and list of actions. "
        "Status: whether it is online. "
        "Telemetry: what it measures or what the camera saw. "
        "Commands: commands from the hub. "
        "Responses: replies back, with the same request number.\n"
        "Why MQTT and Mosquitto. "
        "MQTT (a protocol, that is, an agreement on how devices exchange messages) was created for small devices and unreliable networks: the client fits even into an ESP with its few dozen kilobytes of memory. "
        "And Mosquitto is a lightweight broker: in Docker it is about 20 megabytes, much lighter than RabbitMQ or Kafka. "
        "So it lives comfortably on the Orange Pi next to the hub.\n"
        "Silverback is just a .NET library that the hub and DeviceSdk use to talk to the broker: messages as objects, topics configured in one place. "
        "The ESP boards use their own MQTT libraries, and the broker does not care who is written in which language.\n"
        "A .NET device writes only its own class: which actions it can do and what to do when a command arrives. "
        "Twin, last will, heartbeat and reconnects are handled by DeviceSdk.\n"
        "{i}(pause, point at the bottom line){/i}\n"
        "The main thing here is the line at the bottom. "
        "Any device that speaks these topics shows up by itself in the app, in workflows and in MCP. "
        "There is no HTTP on the devices, and the hub never goes to a device directly.\n"
        "{b}Transition:{/b} Two things make this reliable."
    ),
    "Restart the hub, keep the house": (
        "The first thing: what happens when the hub restarts, for example after an update. "
        "The hub starts with empty memory. "
        "How does it know which devices are at home and which of them are online?\n"
        "(second) After startup the hub subscribes to the twin of all devices at once. "
        "The plus in the topic means 'any device'. "
        "It subscribes to status the same way.\n"
        "(third) And then retained does the work: the broker remembers the last message in each topic and gives it to everyone who subscribes. "
        "So the broker itself gives the hub the whole house.\n"
        "(fourth) Events are intentionally not retained. "
        "Otherwise after every restart the hub would get an old alarm from the camera and send it to Telegram again.\n"
        "(fifth) The result: within a second the hub again knows all the devices and which of them are online. "
        "Nobody has to be polled. "
        "(point at the caption at the bottom) And the devices don't even find out that the hub restarted.\n"
        "(pause, move to the code on the left) Now the code. "
        "It is on the device side, in DeviceSdk, not in the hub. "
        "It is the device that marks twin and status as retained and leaves the broker a last will: 'if I disappear, tell everyone I'm offline'. "
        "Wi-Fi or power is gone, and the broker reports it by itself. "
        "And if the device hangs but the connection is still alive, the last will does not fire: then three missed heartbeats do.\n"
        "And at the bottom is the device's Program.cs: it connects to the broker after startup and reconnects by itself if the broker disappeared.\n"
        "{b}Transition:{/b} The second thing is how the hub gives a command to a device."
    ),
    "A command there and back": (
        "The hub tells the pump 'turn on'. "
        "In Azure there is a direct method for this, here it is MQTT.\n"
        "The hub publishes the command and adds three things: where to reply, a request number and a 30-second expiry.\n"
        "The broker delivers it. "
        "QoS 1 is the delivery guarantee level in MQTT: at least once, which means sometimes twice. "
        "So the pump remembers the numbers it has already executed and skips a duplicate. "
        "Turning a relay on twice is not a problem, but starting the watering twice is already unpleasant.\n"
        "3 and 4. The pump replies with the same number, and the await on the hub completes. "
        "How this looks in code is on the next slide.\n"
        "At the bottom is why we need all this. "
        "First: the pump has no power, and the hub sends 'turn on'. "
        "After 30 seconds the broker drops the command. "
        "So when the power comes back an hour later, the pump will not suddenly turn on by itself.\n"
        "Second: the pump disappeared while the hub is waiting for a reply. "
        "The hub sees offline and returns an error right away, instead of waiting 30 seconds."
    ),
    "The hub side: a command is one await": (
        "{i}(This slide slowly. In the rehearsal it went by the fastest.){/i}\n"
        "This is the same command from the hub side.\n"
        "The hub generates a request number and puts a 'promise of a reply', a TaskCompletionSource, into a dictionary. "
        "Then it publishes the command, and after that it simply awaits with a timeout.\n"
        "{i}(pause){/i} When a reply with the same number arrives, the hub finds the promise and completes it. "
        "Then this await returns the result.\n"
        "Now on the right is the whole path of one command, from top to bottom.\n"
        "\u2022 REST API or MCP tool. The request comes from here: a button in the app, an agent or a workflow. For the hub it is all the same.\n"
        "\u2022 DeviceActionExecutor. A filter before the network: if the value is wrong or the device is offline, the hub replies right away. "
        "And if the action only reads the state, nothing goes to the device at all: the hub replies with the last value it already knows.\n"
        "\u2022 DeviceHub. The same method as on the left: request number, promise in the dictionary, await.\n"
        "\u2022 Silverback. Publishes the command to the broker, to this device's topic.\n"
        "\u2022 Device reply. The device replies with the same number. The hub finds the promise, completes it, and the result goes back up.\n"
        "{i}(pause){/i} And this whole chain is one await. "
        "The caller does not see MQTT at all: for them it is an ordinary call, like HTTP. "
        "And this is the same runtime async that Vlad talked about.\n"
        "{b}If asked about RunContinuationsAsynchronously:{/b} so that the code that received the MQTT reply does not run someone else's code on its thread and does not slow down receiving messages.\n"
        "\n"
        "{b}If the demo fails:{/b} go back to slide 5 and walk through arrows 1-4. Don't debug anything on stage."
    ),
    "Demo": [
        (
            "{b}DEMO 05 (2 min):{/b}\n"
            "In Aspire I press Start on processdevice, and Demo PC appears on the Devices page. "
            "I say: 'No registration: the device just published its twin.'\n"
            "I press Start Calculator, the calculator opens on the laptop, and the app shows 'Start Calculator successfully executed'. "
            "I say: 'This is a command there and back, the four arrows from the previous slide.'\n"
            "In Aspire I press Stop on processdevice, and the status becomes offline. "
            "I say: 'The hub did not poll anyone: it learned about it through the broker.'\n"
            "If Not responding appears instead of offline, I say: 'And this is the missed heartbeats firing.'\n"
            "I don't say 'the broker executed the last will': on a normal Stop the broker does not send the last will.\n"
            "I don't press RESTART or SHUTDOWN on Demo PC: the laptop itself would execute them."
        ),
        (
            "I switch to VS Code, the Copilot chat is already open full screen.\n"
            "I type: {b}'Show me what is happening at home'{/b} (or #show_home_dashboard). The dashboard appears. "
            "I say: 'This is not text from the model. The tool returned a UI, and VS Code showed it right in the chat.'\n"
            "On the dashboard, in the PCDemo card, I press Start Calculator. "
            "The page asks: 'Run 'Start Calculator' on PCDemo?' "
            "I say: 'The button changes the house, so it asks a human first. And the model takes no part here: the button calls the tool directly.' "
            "I press Confirm, the calculator opens and 'Start Calculator successfully executed' arrives.\n"
            "If there is time: I type {b}'What is the state of Frigate?'{/b}. It is a Get action, it only reads the last value, so there is no confirmation.\n"
            "{b}If the demo fails:{/b} I play the backup video, if we manage to record it. "
            "Otherwise I go to slide 13 and walk through the steps. Don't debug anything on stage.\n"
            "{b}Transition:{/b} How is it done? In fact there is not much new here."
        ),
    ],
    "Azure IoT Hub vs our hub": (
        "If you have worked with Azure IoT Hub, this table is for you. "
        "The ideas are the same, only the implementation changed.\n"
        "Device twin. In Azure a twin has two halves: desired, what the cloud wants, and reported, what the device says. "
        "Here it is simpler: the device publishes a retained message with its name and list of actions. "
        "The hub, and anyone who subscribes, immediately knows who it is and what it can do.\n"
        "Connection state. Azure itself raises 'connected' and 'disconnected' events. "
        "Here three things play this role: the retained status, the last will from the broker when a device disappears abruptly, and the heartbeat, for the case when a device hangs but the connection is still alive.\n"
        "Telemetry. In Azure the data from a device goes to the cloud, and then it has to be routed: to Stream Analytics, Functions, storage. "
        "Here each value is a separate topic with a key, and it goes straight into workflows: for example, 'the camera saw a person -> a message to Telegram'.\n"
        "Direct methods. In Azure it is a method call on the device with a timeout. "
        "Here it is what we just saw in the demo: a reply topic, a request number and a 30-second expiry.\n"
        "IoT Edge module. In Azure it is a container on a gateway that processes data next to the devices. "
        "Here the Frigate module inside the hub plays this role: the heavy video recognition happens at home, and only a short event comes to the hub.\n"
        "Security. In Azure a device registers through DPS and has an X.509 certificate or a SAS token. "
        "Here it is simpler: each device has its own login in Mosquitto, and an ACL defines which topics it can write to. "
        "A device cannot pretend to be another device.\n"
        "(pause) What we really don't have is scale to millions of devices and ready-made cloud infrastructure. "
        "For a fleet of devices in the cloud I would choose Azure IoT Hub.\n"
        "{i}(pause){/i} But look at the last row. "
        "Azure IoT Hub devices depend on the cloud: no connection to it, no hub. "
        "Here the broker and the hub stand in the house, and the house does not care what happens outside: an outage at the provider, the cloud or the mobile network. "
        "And if they are on a battery, they work even without power."
    ),
    "What keeps the house running": (
        "The section summary is four things: we check online with a heartbeat, commands have an expiry, duplicates are skipped, state is kept and events are not.\n"
        "{b}Transition:{/b} Now we have a hub that knows all the devices and can control them. "
        "Can something other than a human control it?"
    ),
    "Questions: Building Your Own IoT Hub with MQTT v5 and .NET": QUESTIONS,
    "Bringing AI to the Smart Home": (
        "The house can already do everything by itself. "
        "The next step is to be able to simply talk to it."
    ),
    "06 - agents join the house": (
        "The agents and the hub are highlighted. "
        "The hub exposes an MCP server, and an agent sees the same devices, actions and workflows as a person in the app.\n"
        "{i}(pause){/i} But there is a problem. "
        "An AI assistant over MCP answers with text or a table. "
        "Ask it about the weather and you get a paragraph of text. "
        "A weather app shows a sun and 22 degrees, and you understand everything in a second. "
        "People take in a picture better than text.\n"
        "This is exactly what MCP Apps solve: a tool returns not only data but also a UI. "
        "First I'll show how it looks, and then how it is done."
    ),
    "The hub as an MCP server": (
        "We covered the MCP basics last year: an agent asks the hub what it can do, calls tools and gets typed JSON. "
        "So, briefly.\n"
        "On the left is the AI host: Claude, VS Code or any MCP client. "
        "In the middle is the /mcp endpoint with its own key, not the one the app uses: you can give an agent access without giving it the key to everything. "
        "On the right is the hub: the same devices and workflows, there is no separate logic for AI.\n"
        "What is new, what you just saw, is highlighted in orange. "
        "The host reads the HTML through resources/read and shows it in a sandbox inside the chat. "
        "The buttons in this UI call tools by themselves, without the model.\n"
        "{b}Transition:{/b} How does a tool know which HTML to show?"
    ),
    "Wiring an MCP App": (
        "At the top is the server registration. "
        "Two lines are new here: WithResources and WithMcpApps.\n"
        "At the bottom left is the tool. "
        "An ordinary static method, marked ReadOnly, because it only reads the state of the house. "
        "The McpAppUi attribute says: this tool has a UI, and here is its address, ui://home-management/dashboard.html.\n"
        "On the right is the resource: a method that returns the HTML at the same address. "
        "The file is embedded in the hub assembly. "
        "MimeType tells the host that this is an MCP App.\n"
        "{i}(pause){/i} The link between them is one constant with the address. "
        "On the right, step by step: the agent calls the tool, in the result the host sees a link to the UI, reads the resource at that address, the hub returns the HTML, and the sandbox draws cards from the tool's data.\n"
        "Note: no URL or port. "
        "The host does not make a separate request to the hub for the page, everything goes through the same /mcp.\n"
        "{b}Transition:{/b} And what happens when the user presses a button?"
    ),
    "MCP Apps - a tool that returns a UI": (
        "We just saw steps 1-4: the tool, the link, resources/read, the sandbox. "
        "Next the page greets the host through ui/initialize and gets the tool result, from which it draws the cards (5-6).\n"
        "When the user presses a button, the page sends the host a postMessage, the same JSON-RPC as MCP, with the tools/call method (7). "
        "The host passes the call to the hub (8). "
        "The model takes no part in this.\n"
        "{i}(point at the card at the bottom){/i} And the main thing: a button that changes the house does nothing without a human's OK. "
        "You saw it in the demo: Confirm or Cancel.\n"
        "{b}If asked why through the host:{/b} the page in the sandbox knows neither the hub's address nor the key. "
        "Everything goes through the host, which is already connected."
    ),
    "Questions: Bringing AI to the Smart Home": QUESTIONS,
    "07 - the memory of the house": (
        "The database is highlighted: EF Core and SQLite on the Orange Pi. "
        "Devices, actions and workflows are stored here, and a migration that failed in the middle of an update is a very real scenario. "
        "Let's talk about how to get out of it and how not to get into it a second time."
    ),
    "Broken migration: how to overcome it and how to protect against it": (
        "Everything the hub remembers lives in the database. "
        "And a database on a small board that is updated by a script is a place where sooner or later something breaks."
    ),
    "Questions: Broken migration": QUESTIONS,
    "Finding the ideal architecture for Claude Code instructions": (
        "And finally, about how this house is built. "
        "A good part of the code you saw today was written together with Claude Code."
    ),
    "08 - how the house is built": (
        "The bottom strip is highlighted: development. "
        "The quality of what an agent writes depends on how CLAUDE.md, memory and the project rules are built. "
        "We will show how we got there on Home Management, and which structure of instructions works best."
    ),
    "Questions: Claude Code instructions": QUESTIONS,
    "Links and samples": "Links to the code and the materials today was put together from.",
    "Thank you!": "Thank you! Questions.",
}
