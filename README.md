# EasyEDA Loader+

Search the live JLCPCB / LCSC parts library from inside Altium Designer and add parts – symbol,
footprint, 3D model and BOM fields – to your own library in one click.

A fork of [EasyEDA Loader](https://github.com/expired6978/EasyEDALoader). It installs
**alongside** the original: its own menu entry (**EasyEDA Loader+**) and its own libraries in
`Documents\AltiumEEPlus`, so both can be used side by side.

## Install

Run `EasyEDA-Loader-Plus-Setup.exe`, click **Install** and restart Altium (tested on
Altium Designer 26). The same installer uninstalls it. The installer is not code-signed, so
Windows SmartScreen may show "Windows protected your PC" for a downloaded copy; choose
**More info → Run anyway**.

## Using it

Open **EasyEDA Loader+** from the **File** or **Tools** menu (schematics and PCBs also have an
**EasyEDA Loader+** menu). The window has five tabs:

| Tab | What it does |
| --- | --- |
| **General Search (Part Number/Keyword)** | An LCSC number (`C2040`), a manufacturer part number or a keyword. Paste several LCSC numbers (`C25744 C1525, C2286`) to look them all up at once; they are ticked, ready to add. |
| **Resistors** | Value (`4k7`, `10k`, `100R`), package, tolerance, minimum power, TCR. |
| **Capacitors** | Type (ceramic, tantalum, aluminium, polymer), value (`100n`, `4u7`), package, tolerance, minimum voltage, dielectric. |
| **Inductors & Ferrite Beads** | Type (inductor, power inductor, ferrite bead), value or impedance @ 100 MHz, package, tolerance, minimum current. |
| **Browse Categories** | The JLCPCB category tree, sorted A–Z with part counts, like jlcpcb.com/parts. Type in the finder ("mosfet", "ldo"), pick a sub-category, then refine by keyword and package. **Load more** fetches the next page. |

**In stock**, **Basic parts only** and **Sort by** (Basic first, stock, price low→high or
high→low) apply to every tab. Stock and prices are fetched live from JLCPCB on every search.
Click a row to preview its symbol, footprint and 3D model.

Tick the parts you want and click **Add to library**. Ticked parts stay ticked when you search
again, so a whole BOM can be collected and added in one go. With **Place in schematic** ticked
and a schematic open, the last part added follows the cursor, as with the Place button of the
SCH Library panel.

The import report lists anything that was not added, any part that kept its EasyEDA symbol
instead of your template (and why), and notes such as a footprint pad that EasyEDA's symbol does
not connect (often a thermal pad).

## What each part gets

* **A readable name** – Design Item IDs like `CAP_100nF_10%_50V_X7R_0402`,
  `RES_10k_1%_62.5mW_100ppm_0402`, `SCHOTTKY_40V_3A_SS34_SMA`, `MOSFET_N_30V_5.8A_AO3400A_SOT-23`,
  so the library sorts by part type and the spec can be read at a glance.
* **Comment = value** – resistors, capacitors and inductors show `10k`, `100nF`; diodes show
  their voltage; everything else shows the MPN.
* **BOM fields** – `Manufacturer`, `Manufacturer Part Number`, `LCSC Part #` and
  `JLCPCB Part Class`, plus the LCSC attributes. The description is the MPN followed by the full
  LCSC description.
* **Footprint and 3D model** – the 3D model is centred on the footprint and seated on the board.
* **No duplicates** – a part already in the library (same LCSC number) is reused, not added
  again.

## Symbol templates

The library contains one template symbol per kind of part:

| Template | Used for | Pin names to keep |
| --- | --- | --- |
| `_TEMPLATE_RES`, `_TEMPLATE_CAP`, `_TEMPLATE_IND`, `_TEMPLATE_FB` | resistors, non-polarized capacitors, inductors, ferrite beads | `1`, `2` |
| `_TEMPLATE_CAP_POL` | tantalum, aluminium and polymer capacitors | `+`, `-` |
| `_TEMPLATE_DIODE`, `_TEMPLATE_SCHOTTKY`, `_TEMPLATE_ZENER`, `_TEMPLATE_TVS`, `_TEMPLATE_LED` | single diodes, unidirectional TVS | `A`, `K` |
| `_TEMPLATE_NMOS`, `_TEMPLATE_PMOS` | single and dual enhancement MOSFETs | `G`, `D`, `S` |

Redraw a template however you like, but keep its pin *names*: they are how each pin is matched
to the right pad. Every part of that kind imported afterwards uses your symbol. To update parts
that are already in the library, run **Tools → EasyEDA Loader+: Apply Symbol Templates**. It
redraws every templated part, checks each one, and saves the library only if all of them pass.

### How pins are matched

Pins are matched by **name, never by position**. In an EasyEDA symbol each pin's number is the
footprint pad it connects to, and its name says what it is, so `A`/`K`, `+`/`-` and `G`/`D`/`S`
are read from it. For a polarized capacitor whose pins are not named, the `+` drawn on the
symbol must be clearly next to one pin; when pins are named, the drawn `+` must agree with them.

* **One pin, several pads** – a MOSFET drain on pads 5–8 plus the thermal pad becomes one `D`
  pin connected to pads `5,6,7,8,9` through the footprint model's pin map (as in Altium's Pin
  Mapping dialog).
* **Dual MOSFETs** become a two-part symbol (Q1A, Q1B), one channel per part, whether EasyEDA
  numbers the pins by channel (`G1`, `D1/D2`) or draws the part as two sub-symbols.
* **N or P channel** comes from the LCSC part data.

A part keeps its own EasyEDA symbol (and the report says why) whenever the template cannot be
used with certainty, for example:

* pins without a meaningful name, or two pins with the same role (dual and common-cathode
  diodes, bridge rectifiers, RGB LEDs);
* Kelvin-source MOSFETs, complementary N+P pairs, depletion-mode MOSFETs, or an unknown channel
  type;
* bidirectional TVS diodes, or a TVS whose direction is not stated;
* a polarized capacitor with no pin names and no unambiguous `+`, or a "non-polarized" capacitor
  whose symbol shows a polarity;
* any pin mapping that would put one pad on two different pins of the same part.

## Safety checks

A wrong pin-to-pad connection in a library part would short or open nets on every board that
uses it, with nothing pointing at the cause. So every part is **read back from Altium and
checked before it is saved**, and a part that does not match exactly is not added:

* **Same part everywhere** – the LCSC number you picked, the part details and the EasyEDA
  symbol/footprint must all be for the same part.
* **Symbol** – it must have exactly EasyEDA's pins, part by part. With a template, each template
  pin must connect to exactly the pads worked out above, through the pin map. A symbol with no
  pins, or whose pin numbers disagree with the numbers drawn next to them, is refused.
* **Footprint** – a footprint with a pad the plugin cannot draw exactly (custom polygon pads, a
  pad on a non-copper layer) is refused. Every new footprint is read back pad by pad (number and
  position) and removed again if anything is missing or misplaced. A footprint already in the
  library is reused only if its pads match this part's; otherwise the part gets its own
  footprint, `<name>_<LCSC>`.

## Settings

`Documents\AltiumEEPlus\settings.json`:

| Setting | Meaning |
| --- | --- |
| `LibraryFolder`, `SchLibName`, `PcbLibName` | Where the libraries are (default `Documents\AltiumEEPlus\EasyEDAPlus.SchLib` / `.PcbLib`). |
| `UseSymbolTemplates` | `true` to use the templates, `false` to always keep EasyEDA's symbols. |
| `PlacementMode` | `Cursor` (part follows the cursor) or `Click` (click once to drop it). |
| `PlaceInSchematic`, `CloseDocumentsAfterAdding`, `WindowMaximized` | Remembered from the window. |

Import problems are logged to `import-errors.log` in the library folder.

## Troubleshooting

* **"EasyEDA (or JLCPCB) is limiting requests"** – both sites refuse requests for about a minute
  after a burst. Wait a minute and click **Add** (or **Search**) again; parts already downloaded
  are kept. Adding up to about a dozen parts at a time avoids it.
* **A symbol shows doubled pins** – a part changed by an older version of Apply Symbol
  Templates can have two stacked sets of pins. Run **Apply Symbol Templates** again to redraw it.
* **A part was not added** – the report gives the reason; the details are in
  `import-errors.log`.

## Tests

`Tests/` holds unit tests of the pin matching and an independent checker that reads a saved
`.SchLib`/`.PcbLib` and compares every pin-to-pad connection with EasyEDA's data. See
[Tests/README.md](Tests/README.md).

## Build

Requires the .NET 8 SDK and Altium Designer: run `.\Build.ps1`, which writes
`dist\EasyEDA-Loader-Plus-Setup.exe`.

---

*Original README below.*

# Motivations / Inspirations

Sourcing parts from JLCPCB can be a bit of a pain when you don't have the footprint, the symbol, or the model. 

If you're a user of KiCAD you're in luck as there's a nice project [easyeda2kicad.py](https://github.com/uPesy/easyeda2kicad.py) which will offline convert and pull models for you, and there's another script which integrates this script into KiCAD.

If you're an Altium user, you're stuck either running this script and importing via KiCAD import, or exporting the Altium files from EasyEDA and copying them manually into a footprint.

I used easyeda2kicad as a reference for this project as well as AtliumLibraryLoader script for reference on Altium APIs to manipulate adding parts to libraries

# Usage

Using the extension is pretty straight forward once it is installed, there will be a new Menu option `EasyEDA Loader` while a SchDoc is active, this will open a Modal Dialog which prompts the LCSC Part number e.g. "C2040". Tick which part you want to add after searching and press Add to Library

![Dialog](/Assets/Loader.PNG)

Hitting OK will automatically create `EasyEDA.pcblib` and `EasyEDA.schlib` if they don't already exist in `Documents/AltiumEE`, create the footprint, download the 3d model, create the symbol, add part info, map the footprint to the symbol, then place the component into the active schematic at the bottom left.

# Comparisons

Left EasyEDA, Right Altium after import

## Symbol

![Comparison of EasyEDA Symbol](/Assets/Compare-Symbol.png)

## Footprint

![Comparison of EasyEDA Footprint](/Assets/Compare-Footprint.png)

## 3D Model

![Comparison of EasyEDA 3D](/Assets/Compare-3D.png)

## Part Info

![Comparison of EasyEDA Part Info](/Assets/PartInfo-EEL.PNG)

# Building

You shouldn't need anything special to build, just .NET 4.8, Language v8.0, and probably assembly references to Altium's internal libraries.

The following Assembly references were made and can be found in

```
C:\Program Files\Altium\AD24\System
C:\Program Files\Altium\AD24\System\DotNet\DevExpress.Wpf
```

```
Altium.Controls
Altium.Controls.Skins
Altium.SDK
Altium.SDK.Interfaces
DevExpress.Data.v22.1
DevExpress.Mvvm.v22.1
DevExpress.Printing.v22.1.Core
DevExpress.Utils.v22.1
DevExpress.Xpf.Core.v22.1
DevExpress.Xpf.Grid.v22.1.Core
DevExpress.Xpf.Grid.v22.1
```

# Standalone

The standalone version is a simple WPF app that draws the primitives to a Canvas and was mainly used to validate without having to repeatedly re-launch Altium. Unfortunately doesn't load the step file, but will load the raw obj model, you can also use it to manually save the step or obj.

# Installation

There are two ways to install EasyEDA-Loader.

## Option 1: Install from a Release Archive (Recommended)

Download the latest release archive from the [Releases](https://github.com/your-org/EasyEDALoader/releases) page. The archive contains a ready-to-deploy `dist\` folder alongside `Deploy.ps1`.

1. Extract the archive to any location.
2. Open a PowerShell terminal in that directory.
3. Run the deploy script:

```powershell
.\Deploy.ps1
```

The script will:
- Automatically discover your Altium Designer installation (no hardcoded GUIDs).
- Copy plugin files into the correct `Extensions\EasyEDA-Loader` folder.
- Register the extension in `ExtensionsRegistry.xml`.
- Prompt if Altium Designer is currently running (use `-Force` to skip the prompt).

```powershell
.\Deploy.ps1 -Force      # Deploy even if Altium is running
.\Deploy.ps1 -SkipRegistry  # Copy files only, skip registry update
```

## Option 2: Build & Deploy from Source

If you have the source code, use the build script suite to build, package, and deploy in one step.

### Script Overview

| Script | Description |
|--------|-------------|
| `_Shared.ps1` | Shared helper functions (dot-sourced by other scripts, do not run directly) |
| `Build.ps1` | Builds the plugin (via MSBuild) and optionally the Standalone app (via dotnet) |
| `Package.ps1` | Stages built artifacts into `dist\`, excluding Altium SDK and DevExpress DLLs (provided at runtime) |
| `Deploy.ps1` | Copies `dist\` into the Altium Extensions folder and registers in `ExtensionsRegistry.xml` |
| `All.ps1` | Orchestrates Build, Package, and Deploy in sequence |

### Prerequisites

- Visual Studio 2022 or later with MSBuild (for plugin build)
- .NET SDK 6.0+ (for Standalone build, if using `-IncludeStandalone`)
- Altium Designer 24 installed on the target machine
- PowerShell 5.1+ (run as Administrator when deploying)

### Quick Start

```powershell
cd path\to\EasyEDALoader

# Build, package, and deploy in one command:
.\All.ps1

# Debug build:
.\All.ps1 -Configuration Debug

# Deploy even if Altium Designer is currently running:
.\All.ps1 -Force

# Also build the Standalone viewer app:
.\All.ps1 -IncludeStandalone
```

### Running Steps Individually

```powershell
# Step 1: Build the plugin (and optionally Standalone)
.\Build.ps1
.\Build.ps1 -Configuration Debug
.\Build.ps1 -IncludeStandalone

# Step 2: Stage files into dist\
.\Package.ps1
.\Package.ps1 -IncludeStandalone

# Step 3: Deploy into Altium Designer
.\Deploy.ps1
.\Deploy.ps1 -Force
.\Deploy.ps1 -SkipRegistry
```

### DLL Bundling Strategy

The build scripts follow the same deployment pattern as the AltiumMCP extension. Only third-party and polyfill DLLs that Altium Designer does **not** ship are bundled alongside the plugin:

**Bundled with the plugin:**
| DLL | Purpose |
|-----|---------|
| `EasyEDA-Loader.dll` | The plugin |
| `EasyEDA-Loader.Ins` | Server manifest |
| `EasyEDA-Loader.rcs` | Menu resources |
| `EasyEDA-Loader.dll.config` | Assembly binding redirects |
| `Microsoft.Bcl.AsyncInterfaces.dll` | Async/await polyfill |
| `Newtonsoft.Json.dll` | JSON serialization |
| `System.Buffers.dll` | Span\<T\> / Memory\<T\> |
| `System.IO.Pipelines.dll` | Stream pipe processing |
| `System.Memory.dll` | Memory\<T\> support |
| `System.Numerics.Vectors.dll` | SIMD Vector\<T\> |
| `System.Runtime.CompilerServices.Unsafe.dll` | Unsafe ref operations |
| `System.Threading.Tasks.Extensions.dll` | ValueTask support |
| `System.ValueTuple.dll` | ValueTuple support |

**NOT bundled (provided by Altium Designer at runtime):**
`Altium.SDK.dll`, `Altium.SDK.Interfaces.dll`, `Altium.Controls.dll`, `Altium.Controls.Skins.dll`, and all `DevExpress.*.dll` (v22.1).

## Known Issues
The 3D model is not places *quite* right, something is still different from the reported translation and the actual. See [EeFootprint3dModel](/EasyEDA-Loader/FootprintShapes/EeFootprint3dModel.cs) for more information and how and where it retrieves model info from.
