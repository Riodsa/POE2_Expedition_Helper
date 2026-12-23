# PoE2 Expedition OCR, Logbook Rumors & Quick Price Search

A lightweight standalone companion app for **Path of Exile 2**, built with **.NET 8 WPF** — designed to run smoothly alongside **PoE2 Overlay (Overwolf)** or **Exile Exchange 2** with **no `Ctrl+D` conflict**, no clipboard interference, no cluttered floating HUD bars, and 100% ToS-compliant operation (uses Screen Capture + Windows Native OCR without touching game memory).

## Key Features
1. **Quick Item Price Search (`Alt+F`)**
   - Press `Alt+F` in-game or from the desktop to search for item prices immediately (supports typo-tolerant fuzzy matching and category filtering).
   - Displays live prices from **poe.ninja (PoE2)** in **Divine / Exalted / Chaos** with actual in-game currency icons, a 7-day trend sparkline, and a stack quantity multiplier (`Qty`) — press `Esc` to hide back to the System Tray instantly.
2. **Expedition Logbook Island Rumors (`Alt+Q` OCR + 20-Island Cheat Sheet)**
   - While hovering over an **Uncharted Waters** island before using an Expedition Logbook, press `Alt+Q` (or enable `Alt+A` Auto-Scan). The app reads the Island Rumors on screen and displays borderless floating labels showing the **Tier (`[S]` / `[A]` / `[B]` / `[C]`) + island/boss name + highlights**, along with a summary recommendation on whether to run the Logbook.
   - Includes a **Logbook Rumors** tab inside the app to search and filter all 20 islands (customizable at `%AppData%\Poe2Overlay\rumors.json`).
3. **Expedition Runeshape Price Overlay (`Alt+Q` / Auto-Scan `Alt+A`)**
   - Uses **Windows OCR (`Windows.Media.Ocr`)** to scan reward entries in the **Runeshape Combinations** window and renders **click-through, borderless** price labels + in-game currency icons beside each row, including stack totals (`3x = ...`) and a `★ BEST` badge.

## How to Use
1. Set your Path of Exile 2 Display Mode to **Windowed Fullscreen** (or **Windowed**).
2. Launch **PoE2 Overlay** from the **Start Menu** (press the Windows key and type `PoE2 Overlay`), the **Desktop** shortcut, a **Taskbar** pin, or directly via the single-file executable **`dist\Poe2Overlay.exe`** (no `.bat` script needed).
   - If the app is already minimized to the System Tray, launching the icon again brings the window straight to the foreground.
   - You can enable **Start with Windows** in the **Settings & Hotkeys** tab.
3. Select your current League and click **Sync** (market data automatically refreshes every 15 minutes).
4. When opening the **Runeshape Combinations** window, press **`Alt+Shift+Q`** once to drag a calibration box around the reward list (when hovering over Uncharted Waters islands outside that box, pressing `Alt+Q` automatically scans around your cursor).

## Default Hotkeys (Customizable in Settings & Hotkeys)
| Hotkey | Action |
| :--- | :--- |
| `Alt+F` | Open Quick Item Price Search window |
| `Alt+Q` | Scan Runeshape prices / read Logbook Island Rumors (OCR) |
| `Alt+A` | Toggle Expedition Auto-Scan mode |
| `Alt+Shift+Q` | Drag to calibrate the Runeshape scan region |
| `Escape` | Hide OCR overlay / minimize search window back to System Tray |

## Build, Install / Update & Test
```powershell
# Build a single-file .exe (dist\Poe2Overlay.exe) and install as a Windows App (Start Menu + Desktop + Installed Apps)
.\Install-App.ps1

# (Optional) Build a self-contained executable for machines without .NET 8 installed
.\Install-App.ps1 -SelfContained

# Build & run the test suite
dotnet build Poe2Overlay.sln --no-restore -c Release -m:1
dotnet run --project Poe2Overlay.Tests\Poe2Overlay.Tests.csproj -c Release --no-build
```

To uninstall, remove **PoE2 Overlay** from **Windows Settings → Apps → Installed apps** just like any standard Windows application.
