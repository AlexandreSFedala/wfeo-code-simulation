# HOW TO: Smart Platform Simulation

A Transit simulation (`Program.cs`) and analytics dashboard (`dashboard.py`) evaluating our four-tier predictive crowd indication system across a 14-station, 3-train, 8-carriage rail corridor.

## Files Overview
- **`Program.cs` & `.csproj`** — C# / Raylib simulation source code (automatically saves stop data to `hackathon_sim_results.csv` when closed).
- **`dashboard.py`** — Python script that reads `hackathon_sim_results.csv` and plots a report.
- **`hackathon_sim_results.csv`** — Pre-recorded benchmark dataset (7,958 stops) so you can generate our report's graphs immediately without running a long simulation first.

---

## 1. How to Obtain & Run the Simulation

### Windows
1. Click **Releases** on the right-hand sidebar of this GitHub page and download the latest release (**v1.1**) **`SmartPlatform-Windows.zip`**.
2. **Extract the entire ZIP folder** (right-click → *Extract All*). Do not run the `.exe` directly from inside the zip—`SmartPlatform.exe` and `raylib.dll` must stay extracted together in the same folder.
3. Double-click **`SmartPlatform.exe`** to launch.
   - *Note:* Because the app is unsigned, Windows Defender may show a warning. Click **More info → Run anyway**.

### macOS & Linux (Run from Source)
1. Install the **.NET 8.0 SDK** from [dotnet.microsoft.com/download](https://dotnet.microsoft.com/download).
2. Download this repository (click the green **Code** button → **Download ZIP**, then extract it).
3. Open **Terminal** inside the extracted folder (on Mac: right-click the folder → *New Terminal at Folder*).
4. Run:
   ```bash
   dotnet run -c Release

---

## 2. Simulation Controls

> **Important:** The simulation launches in **Time Skip mode** (`TIME SKIP ACTIVE`, 600x speed) with predictive LEDs **OFF** so data can be gathered quickly. **Press `F`** at any time to switch to Real-Time view.

| Input | Action |
| :--- | :--- |
| **`F`** | Toggle **Time Skip (600x)** ↔ **Real-Time** view |
| **`P`** | Toggle **Four-Tier Predictive LEDs** (`ACTIVE` / `DISABLED`) |
| **`Tab`** | Switch tracked train (Trains 1–3) |
| **`R`** | Reset simulation and clear current log |
| **`Right-Click + Drag`** | Pan camera along the 14-station corridor |
| **`Scroll Wheel`** | Zoom in / out |
| **`Left-Click` (Real-Time)** | Click any carriage to view live sensor fusion telemetry (weight + IR drift), or drag the top-bar sliders (`Organisation`, `Selflessness`, `LED Awareness`, `Reduced Mobility`) |

When you **close the simulation window**, it automatically saves all logged stops to **`hackathon_sim_results.csv`** in the same folder (overwriting the previous file).

---

## 3. How to Run `dashboard.py` (Python Analytics Dashboard)

Because `dashboard.py` is a separate Python script, run it from a terminal in the same folder as your `hackathon_sim_results.csv` (double-clicking `.py` files typically will not display the charts).

**Requirement:** Install [Python 3.10+](https://www.python.org/downloads/) *(Windows users: make sure to check **"Add python.exe to PATH"** during installation).*

1. **Open a terminal in your extracted folder:**
   - **Windows:** Open the folder in File Explorer, click the address bar at the top, type `cmd`, and press **Enter**.
   - **Mac:** Right-click the folder in Finder and select **New Terminal at Folder**.
2. **Install the required libraries (first time only):**
   - Windows:
     ```bash
     pip install pandas numpy "matplotlib>=3.9.0"
     ```
   - Mac / Linux:
     ```bash
     pip3 install pandas numpy "matplotlib>=3.9.0"
     ```
3. **Generate the graphs:**
   - Windows:
     ```bash
     python dashboard.py
     ```
   - Mac / Linux:
     ```bash
     python3 dashboard.py
     ```

A 6-panel dashboard window will open showing System Clearance Time, Platform Abandonment, Daily Throughput, Carriage Load, Peak Rush-Hour Stats, and Clearance Variance.

---

## 4. Steps for a short test of our code
1. **Optional:** Run `python dashboard.py` right away to reproduce the exact graphs from our report using the included `hackathon_sim_results.csv`.
2. Launch the simulation and let **Time Skip** log ~1,500 baseline stops (~15 seconds).
3. Press **`P`** to enable the predictive LEDs and let it log another ~1,500 stops.
4. Press **`F`** to view the simulation in Real-Time, pan/zoom along the stations, and click a carriage to inspect live sensor telemetry.
5. Close the simulation window to export your fresh CSV, then run `python dashboard.py` to view the live before-and-after results.
````[cite: 1, 2, 8]
