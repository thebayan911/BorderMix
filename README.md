<p align="center"><img src="assets/icon.png" width="96" alt="BorderMix icon"></p>

<h1 align="center">BorderMix</h1>

<p align="center">
Battery levels of wireless headsets, mice, keyboards and gamepads, and a per-app volume mixer,<br>
in one small panel in the Windows tray.
</p>

<p align="center"><img src="assets/screenshot.png" alt="The BorderMix panel, its settings page and the taskbar widget"></p>

[Українською ↓](#українською)

## Features

- **Battery level** of wireless headsets, mice, keyboards and gamepads, with the charging state: Logitech, Razer, SteelSeries, HyperX, Corsair, Pulsar, Sony and Xbox, and any Bluetooth device that reports its battery to Windows.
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

| Devices | Connection | How BorderMix reads the battery | Status |
|---|---|---|---|
| Logitech G735 headset | USB dongle | Logitech "Centurion" | Tested |
| Logitech PRO 2 LIGHTSPEED mouse | LIGHTSPEED receiver | HID++ 2.0 | Tested |
| Other Logitech mice and keyboards with HID++ 2.0 battery reporting | LIGHTSPEED, Unifying or Bolt receiver (every paired device), cable or Bluetooth | HID++ 2.0 | Should work, not tested |
| Logitech G headsets: G533, G535, G633, G733, G933, G935, PRO X Wireless | USB dongle | HID++ 2.0 | Should work, not tested |
| Other Logitech G headsets with the same dongle protocol as the G735 | USB dongle | Logitech "Centurion" | May work, not tested |
| Razer wireless mice and keyboards, about 45 models: DeathAdder, Viper, Basilisk, Naga, Cobra, Orochi V2, Pro Click, Mamba, Lancehead, Atheris, BlackWidow V3 and V4, DeathStalker V2 Pro | HyperSpeed dongle or cable | Razer feature report | Should work, not tested |
| SteelSeries Arctis 1, 7, 7X, 7P, 7+, Pro Wireless; Arctis Nova 3P, 3X, 5, 5X, 7, 7X, 7P, Nova Pro Wireless | USB dongle | SteelSeries HID report | Should work, not tested |
| SteelSeries Aerox 3, 5 and 9 Wireless, Prime Wireless, Prime Mini Wireless, Rival 3 Wireless | Dongle or cable | SteelSeries HID report | Should work, not tested |
| HyperX Cloud II Wireless, Cloud Alpha Wireless, Cloud Alpha 2 Wireless | USB dongle | HyperX HID report | Should work, not tested |
| Corsair Void wireless headsets | USB dongle | Corsair HID report | Should work, not tested |
| FIFINE HT6 headset | USB dongle | FIFINE HID report | Should work, not tested |
| Pulsar X2 V2 family, Kysona M600, some VXE mice | Dongle | Pulsar HID report | Should work, not tested |
| Sony DualShock 4, DualSense, DualSense Edge | USB, Sony wireless adapter, Bluetooth (see below) | Status byte in the controller's own report | Should work, not tested |
| Xbox controllers | Xbox Wireless Adapter or USB receiver | XInput: 4 rough steps | Should work, not tested |
| Any Bluetooth device whose battery level Windows shows in **Settings → Bluetooth & devices** | Bluetooth | The level Windows keeps | Should work, not tested |

Notes:

- **Bluetooth:** a device shows up only if Windows itself knows its battery level. Windows does not say whether a Bluetooth LE device is connected, so BorderMix shows it as connected while Windows keeps its level.
- **Sony controllers on Bluetooth:** Windows gets the level only after Steam or DS4Windows switches the controller to its full report. BorderMix does not switch it, because that stops the controller in some games.
- **One device, two ways:** a headset on its own dongle and on Bluetooth shows once.

Not supported on purpose:

- **Corsair Slipstream mice and keyboards:** to read the battery, the device must go to "software mode". That turns off its onboard lighting and profiles and conflicts with iCUE.
- **Razer headsets (BlackShark V2 Pro and others):** their battery query can make the dongle stop working until it is plugged in again.

Not supported yet: Logitech PRO X 2 and G522, Audeze, ASTRO, EPOS, Jabra, Poly, Sony INZONE.

**Help to test.** Run `BorderMix.exe --probe probe.txt` and open an issue with the file. Do it when your device does not show up, and also when it works: then it moves to "Tested".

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

- Logitech mice, keyboards and G headsets: HID++ 2.0 battery features (0x1004, 0x1000, 0x1001, 0x1F20), on every slot of the receiver.
- G735 headset: the "Centurion" protocol of the dongle (271-byte HID reports).
- Razer: the 90-byte feature report, power commands 07 80 and 07 84.
- SteelSeries, HyperX, Corsair, FIFINE, Pulsar: one vendor HID report out, one answer in.
- Sony controllers: the battery byte in the report the controller sends anyway. BorderMix sends nothing to it.
- Xbox controllers: XInput.
- Bluetooth: the battery level that Windows keeps for each device.
- Volumes and level meters: Windows Core Audio.
- Output switch: the same Windows interface the Sound settings use.
- The battery is read once a minute, right after a USB device is plugged in, and after the PC wakes up.

The protocol details come from the public notes and open-source work of [HeadsetControl](https://github.com/Sapd/HeadsetControl), [OpenRazer](https://github.com/openrazer/openrazer), [rivalcfg](https://github.com/flozz/rivalcfg), [Solaar](https://github.com/pwr-Solaar/Solaar) and the Linux `hid-playstation` and `hid-pulsar` drivers. BorderMix has its own implementation and contains no code from them.

BorderMix is not affiliated with Logitech, Razer, SteelSeries, HP (HyperX), Corsair, FIFINE, Pulsar, Sony or Microsoft. All product names are trademarks of their owners.

## License

[MIT](LICENSE). You can use, change and share BorderMix freely, also in commercial projects; keep the copyright notice.

---

## Українською

**BorderMix** — маленька панель у треї Windows: заряд бездротових гарнітур, мишок, клавіатур і геймпадів і мікшер гучності для кожної програми.

### Що вміє

- Заряд гарнітур, мишок, клавіатур і геймпадів, стан заряджання: Logitech, Razer, SteelSeries, HyperX, Corsair, Pulsar, Sony, Xbox і будь-який Bluetooth-пристрій, заряд якого бачить Windows.
- Графік заряду за 24 години або 7 днів.
- Прогноз за вашим використанням: скільки ще вистачить і на скільки вистачає повного заряду.
- Значок у треї показує найменший заряд числом.
- Віджет на панелі задач біля годинника з усіма пристроями.
- Сповіщення про низький заряд на рівні, який ви обираєте для кожного пристрою.
- Перемикання виходу звуку (наприклад, гарнітура або монітор) одним кліком.
- Загальна гучність і повзунок для кожної програми з живим рівнем сигналу.
- Свої назви пристроїв, 8 кольорових тем, 11 мов.
- Без інтернету, без телеметрії, без акаунта.

### Пристрої

Перевірено на Logitech G735 і PRO 2 LIGHTSPEED. Решта з таблиці вище має працювати, але ще не перевірена на справжніх пристроях.

Не підтримуються навмисно:

- Мишки й клавіатури Corsair Slipstream: щоб прочитати заряд, їх треба перевести в «програмний режим». Тоді вимикаються підсвітка і профілі з пам'яті пристрою, і це конфліктує з iCUE.
- Гарнітури Razer (BlackShark V2 Pro та інші): запит заряду може «повісити» донгл до наступного підключення.

Допоможіть перевірити: запустіть `BorderMix.exe --probe probe.txt` і відкрийте issue з цим файлом. І коли пристрій не видно, і коли все працює.

### Встановлення

1. Завантажте zip з [Releases](../../releases). Файл `win-x64.zip` працює без нічого. Файл `needs-dotnet8.zip` менший, але потребує .NET 8 Desktop Runtime.
2. Розпакуйте `BorderMix.exe`, наприклад, у `%LOCALAPPDATA%\Programs\BorderMix`.
3. Запустіть. Якщо SmartScreen питає: **Докладніше**, потім **Виконати в будь-якому разі**.
4. Клік по значку в треї відкриває панель. Шестірня відкриває налаштування: там мова, колір і автозапуск.

### Дані

Програма не ходить в інтернет. Дані лежать у `%LOCALAPPDATA%\BorderMix`: налаштування, історія заряду за 30 днів і журнал помилок.

### Ліцензія

MIT: можна вільно використовувати, змінювати й поширювати, у тому числі комерційно, якщо зберегти копірайт.
