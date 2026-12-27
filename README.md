<p align="center"><img src="docs/logo.png" width="72" alt=""></p>
<h1 align="center">Fettle</h1>
<p align="center">Find out what is wrong with a Windows laptop, and what to do about it.</p>
<p align="center">Windows 10 and 11 · Free and open source · Works offline</p>

![The overview page, with a live drawing of the laptop, its temperature and the problems found](docs/screenshots/overview.png)

## What it is

Fettle is a desktop app for laptops that are slow, hot, crashing or wearing out. It reads the hardware, tests it, and explains in plain English what it found, how it knows and what to do next. It also looks after the laptop: updates, disk space, battery charging, fans and unwanted Windows extras.

"In fine fettle" is an old way of saying in good condition.

## Why it was built

When a laptop gets slow or starts failing, it is hard to find out why. One tool shows temperatures, another reads the drive, a third tests memory, and most of them give you numbers without saying whether they are bad. It is easy to replace a laptop that only needed a new battery, or to buy memory that does not fit.

Fettle puts those checks in one place and follows a few rules:

- **Show the proof.** Every problem comes with its evidence, the exact rule behind it and a next step.
- **Never guess.** A reading that is not available is shown as not available, never as zero or as fine.
- **Ask first.** You see the full list before anything changes, and settings can be put back.
- **Stay private.** There is no account and no tracking, and nothing about your laptop is uploaded.
- **Stay free.** There is no paid version. The code is open, so anyone can check what it does.

## Features

### Find problems

- **Check-up:** one button for a laptop that is slow, hot or crashes. In about two minutes it finds which programs keep it busy, reads the crashes Windows recorded, tests memory, drive and cooling, and says what to do first.
- **16 tests:** processor, memory, drive, graphics, charger, two battery tests, Wi-Fi, Bluetooth, USB ports, screen, keyboard, touchpad, speakers, microphone and camera. No test writes test data to a drive.
- **Background watch:** off by default. It tells you when something new goes wrong.

![The tests page](docs/screenshots/tests.png)

### Know your hardware

- **Parts:** processor, memory, drives with wear and errors, battery wear and cycles, graphics, network and firmware.
- **Live sensors:** temperatures, speeds and load, drawn on a map of the laptop.
- **Upgrade advice:** what is worth replacing, what fits, and how sure Fettle is. Only the maker's own documentation counts as confirmed.

![The hardware page](docs/screenshots/hardware.png)

![The upgrades page](docs/screenshots/upgrades.png)

### Look after it

- **Battery care:** set a charge limit, let the battery rest while the charger runs the laptop, or charge fully once. For ThinkPads with Lenovo's power driver.
- **Updates:** apps, Windows and drivers, with live progress. Apps come only from Microsoft's winget and Store catalogues.
- **Disk space:** frees space with Windows' own cleaners and optimises drives.

![Battery care, updates and disk clean-up](docs/screenshots/battery.png)

- **Fan control:** leave it on Automatic or choose a speed. The laptop takes over again when it gets hot. For most ThinkPads.

![The fan page](docs/screenshots/fans.png)

- **Windows clean-up:** turns off telemetry, ads and suggestions, stops programs from starting with Windows, and removes unwanted apps. Parts that Windows Update or your hardware need are never offered.

![The clean-up page](docs/screenshots/cleanup.png)

### Keep a record

- **History:** one entry a day, kept only on your computer, with what changed since the first.
- **Report:** a PDF or a single web page to share with a repair shop or a buyer. The serial number is left out unless you include it.

## Install

1. Download `Fettle-1.0.1-setup.exe` from the [latest release](https://github.com/adon27/fettle/releases/latest).
2. Run it. It is not signed yet, so Windows may show "Windows protected your PC". Choose **More info**, then **Run anyway**.
3. The installer asks whether to add the PawnIO sensor driver. It is optional, and gives you processor temperature, fan speed and fan control.

Fettle opens without administrator rights. Some readings, updates and fan control need them, and the app says so where it matters. Press F11 for full screen.

## Limits

- So far it has been tested mainly on one laptop, a ThinkPad E14. Reports from other models are very welcome.
- Wear and errors of SATA and USB drives need administrator rights. Most USB adapters with a SATA drive work; USB adapters with an NVMe drive are not supported yet.
- "Always open as administrator" (Settings page, off by default) starts Fettle from a scheduled task, so Windows no longer asks. Programs already running under your account could misuse any app started this way.
- When Fettle runs as administrator, Edge still draws its window with normal rights. A harmful program already running under your account could therefore press Fettle's buttons for you. It cannot make Fettle do anything that has no button.
- Processor temperature and fan speed need administrator rights and the separate [PawnIO](https://pawnio.eu) driver. Fettle offers to install it and never does so by itself. Fan speed works on most ThinkPads. Without them the app shows the firmware's thermal zone and labels it so.
- Fan control (Care, Fans) works on ThinkPads with the same requirements. It starts automatic, gives up any speed at which the fan stands still, and hands the fan back to the laptop at 85 °C, during sleep, and when Fettle ends or crashes. Laptops with two fans get one setting for both.
- The battery test measures the battery under the use it gets during the test, so the hours it gives are an estimate. While it runs, Fettle notes the latest percentage in its own folder, to recognise a laptop that cut out.
- The graphics test checks calculations and graphics memory on each chip. It does not draw, so faults in the video output show only in the screen test.
- The Wi-Fi test includes the router and the walls between. Repeat it close to the router before blaming the laptop.
- The memory test reaches only free memory. A full test has to run before Windows starts.

## Build from source

Needs Windows 10 or 11 (x64), the [.NET 10 SDK](https://dotnet.microsoft.com/download) and the WebView2 Runtime.

```powershell
dotnet run --project src/Fettle.App
dotnet test
```

To make a folder that runs without .NET installed:

```powershell
dotnet publish src/Fettle.App -c Release -r win-x64 --self-contained -o artifacts/Fettle
```

### Installer

```powershell
winget install JRSoftware.InnoSetup
winget install Microsoft.VisualStudio.2022.BuildTools --override "--add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

This makes `artifacts\installer\Fettle-<version>-setup.exe`. It asks whether to download and install the PawnIO sensor driver, and does so only on yes. It also adds the WebView2 Runtime when Windows lacks it. The driver is checked against a fixed hash and the runtime against Microsoft's signature before either is opened. Uninstalling keeps your history unless you say otherwise, and leaves PawnIO, because other programs may use it.

`artifacts\Fettle-test-kit` is a folder for trying Fettle on other laptops without installing it. See [testing/README.txt](testing/README.txt).

## Project layout

- `src/Fettle.Core`: readings, rules (`IssueEngine.cs`), tests and the report
- `src/Fettle.App`: the window, and the interface in `wwwroot`
- `src/Fettle.Host`: the small starter in C that protects the installed app from injected .NET settings
- `tests/Fettle.Core.Tests`: unit tests
- `installer`: the setup program
- `testing`: the kit for trying Fettle on other laptops
- `docs`: pictures for this page

History and settings are in `%LOCALAPPDATA%\Fettle`. Set `FETTLE_DATA` to another folder to try things without touching them. Clean-up is then a rehearsal: it works on a separate registry key and removes no app.

To work on the interface in a browser, run `Fettle.exe --export src/Fettle.App/wwwroot/dev/sample.json` and serve `wwwroot`. The file describes your computer, so git ignores it.

## Licence

Fettle is developed by [ADON DOMINIC](https://github.com/adon27).

It is free software under the [GNU GPL, version 3 or later](LICENSE). You may use, change and share it, and versions you distribute must stay open under the same licence. It comes with no warranty.

To help, see [CONTRIBUTING.md](CONTRIBUTING.md). Licences of the parts it uses are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Built with

[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0), Microsoft WebView2, and the Geist typeface (OFL-1.1).
