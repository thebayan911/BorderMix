<p align="center"><img src="assets/icon.png" width="96" alt="BorderMix icon"></p>

<h1 align="center">BorderMix</h1>

<p align="center">
Battery levels of wireless Logitech devices and a per-app volume mixer,<br>
in one small panel in the Windows tray.
</p>

<p align="center"><img src="assets/screenshot.png" alt="The BorderMix panel, its settings page and the taskbar widget"></p>

[Українською ↓](#українською)

## Features

- **Battery level** of a Logitech headset and mouse, with the charging state.
- **History chart** for 24 hours or 7 days.
- **Forecast** from your own usage: time left now, and how long a full charge lasts.
- **Tray icon** with the lowest level as a number.
- **Taskbar widget** next to the clock with every device, for example `🎧 69%  🖱 93%`.
- **Low battery alert** at a level you pick for each device (10, 20, 30 or 40%, or off).
- **Output switch**: move all sound between devices (for example headset and monitor) in one click.
- **Mixer**: master volume and one slider per app, each with a live level meter.
- **Your own device names.**
- **8 colour themes.** One of them follows the Windows accent colour.
- **11 languages**: English, Українська, Deutsch, Polski, Español, Français, Português (BR), Italiano, Türkçe, 日本語, 简体中文.
- **Private**: no internet access, no telemetry, no account.

## Supported devices

| Device | Connection | Protocol | Status |
|---|---|---|---|
| Logitech G735 headset | USB dongle | Logitech "Centurion" | Tested |
| Logitech PRO 2 LIGHTSPEED mouse | LIGHTSPEED receiver | HID++ 2.0 | Tested |
| Other Logitech mice and keyboards with HID++ 2.0 battery reporting | LIGHTSPEED, Unifying or Bolt receiver, or a cable | HID++ 2.0 | Should work, not tested |
| Other Logitech G headsets that use the same dongle protocol as the G735 | USB dongle | Logitech "Centurion" | May work, not tested |

For now BorderMix reads one device per receiver: with a mouse and a keyboard on the same Unifying or Bolt receiver, only one of them shows up.

Run `BorderMix.exe --probe probe.txt` and open an issue with the file if your device does not show up.

## Install

1. Download the latest zip from [Releases](../../releases):
   - `BorderMix-vX.Y.Z-win-x64.zip` needs nothing else installed.
   - `BorderMix-vX.Y.Z-win-x64-needs-dotnet8.zip` is much smaller, but needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
2. Unzip `BorderMix.exe` to a folder of your choice, for example `%LOCALAPPDATA%\Programs\BorderMix`.
3. Run `BorderMix.exe`. The exe is not code-signed, so Windows SmartScreen can ask first: click **More info**, then **Run anyway**.
4. Click the tray icon to open the panel. Open settings with the gear icon and turn on **Start with Windows**.

Tested on Windows 11.

## Privacy

BorderMix does not connect to the internet. It keeps its data in `%LOCALAPPDATA%\BorderMix`:

| File | Contents |
|---|---|
| `state.json` | Settings and the last known battery levels |
| `history\*.csv` | Battery levels for the last 30 days |
| `bordermix.log` | Errors, up to 512 KB |

Delete the folder to reset everything.

## Build from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). There are no NuGet packages.

```powershell
dotnet build -c Release
```

One self-contained exe, like the release:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o out
```

## Command line

| Option | What it does |
|---|---|
| `--tray` | Start without opening the panel (autostart uses it) |
| `--probe file.txt` | Write what BorderMix sees: HID devices, batteries, audio devices and apps |
| `--selftest file.txt` | Run the built-in checks: volume control, history, forecast, all language files |
| `--shot file.png` | Draw the panel with demo battery data to PNG files |
| `--lang xx`, `--theme id` | Language and theme for `--shot` |

## Add a language

1. Copy `Lang/en.json` to `Lang/<code>.json`, for example `Lang/nl.json`.
2. Translate the values. Keep the `{0}` placeholders.
3. Add the code and the language's own name to `Languages` in `Loc.cs`.
4. If the language has its own plural rules, add them to `Loc.Category` and add the `day_…` forms.
5. Run `BorderMix.exe --selftest test.txt`. It checks that every key and placeholder is there.

## How it works

- Mice and keyboards: HID++ 2.0 battery features (0x1004, 0x1000, 0x1001) through the receiver.
- G735 headset: the "Centurion" protocol of the dongle (271-byte HID reports).
- Volumes and level meters: Windows Core Audio.
- Output switch: the same Windows interface the Sound settings use.
- The battery is read once a minute, right after a USB device is plugged in, and after the PC wakes up.

BorderMix is not affiliated with Logitech. Logitech, LIGHTSPEED and G735 are trademarks of Logitech.

## License

[MIT](LICENSE). You can use, change and share BorderMix freely, also in commercial projects; keep the copyright notice.

---

## Українською

**BorderMix** — маленька панель у треї Windows: заряд бездротових пристроїв Logitech і мікшер гучності для кожної програми.

### Що вміє

- Заряд гарнітури і мишки, стан заряджання.
- Графік заряду за 24 години або 7 днів.
- Прогноз за вашим використанням: скільки ще вистачить і на скільки вистачає повного заряду.
- Значок у треї показує найменший заряд числом.
- Віджет на панелі задач біля годинника з усіма пристроями.
- Сповіщення про низький заряд на рівні, який ви обираєте для кожного пристрою.
- Перемикання виходу звуку (наприклад, гарнітура або монітор) одним кліком.
- Загальна гучність і повзунок для кожної програми з живим рівнем сигналу.
- Свої назви пристроїв, 8 кольорових тем, 11 мов.
- Без інтернету, без телеметрії, без акаунта.

### Встановлення

1. Завантажте zip з [Releases](../../releases). Файл `win-x64.zip` працює без нічого. Файл `needs-dotnet8.zip` менший, але потребує .NET 8 Desktop Runtime.
2. Розпакуйте `BorderMix.exe`, наприклад, у `%LOCALAPPDATA%\Programs\BorderMix`.
3. Запустіть. Якщо SmartScreen питає: **Докладніше**, потім **Виконати в будь-якому разі**.
4. Клік по значку в треї відкриває панель. Шестірня відкриває налаштування: там мова, колір і автозапуск.

### Дані

Програма не ходить в інтернет. Дані лежать у `%LOCALAPPDATA%\BorderMix`: налаштування, історія заряду за 30 днів і журнал помилок.

### Ліцензія

MIT: можна вільно використовувати, змінювати й поширювати, у тому числі комерційно, якщо зберегти копірайт.
