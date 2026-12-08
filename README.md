# CombatLR

Releases page: https://github.com/tonygoacher/CombatLR/releases

CombatLR is a GPS-based combat royale / laser-tag system built around ESP32 game units and a companion .NET MAUI mobile application. The game units handle player GPS positioning within current safe zone, weapon/health/bonus pickups, infrared firing and hit detection, audio, game state and display output. The mobile app is used to prepare game plans, work with site maps, discover and configure units, and control games.

This README describes the repository as it currently exists. Refer to the individual project files for implementation and build details.

Check https://https://combatlr.org for getting started guides.

## Repository layout

| Path | Purpose |
| --- | --- |
| `Firmware/` | ESP32-S3 firmware, built with PlatformIO and Arduino. Includes game state, timing and zones, GPS/map conversion, networking, weapons, pickups, audio, and display/graphics. |
| `CombatLR.mobile/` | .NET MAUI mobile app for site maps, game-plan editing, player/team setup, device discovery and game control. |
| `CombatlrMapBuilder/` | Windows/WPF tool for calibrating a site map and exporting the runtime map package. |
| `CombatLR_GpsSimulator/` | Windows/WPF tool for supplying simulated NMEA GPS data during firmware development and testing. |
| `Electronics/`, `DocsAndIdeas/` | Supporting hardware material, notes and design ideas. |

## Firmware

The firmware project is in `Firmware/`. Its PlatformIO configuration is `Firmware/platformio.ini`, with the `esp32s3_n16r8` environment for the ESP32-S3 and LittleFS.

Build from the firmware directory with PlatformIO CLI installed:

```sh
cd Firmware
pio run
```

### Installing firmware

Firmware releases are published at the [CombatLR GitHub releases page](https://github.com/tonygoacher/CombatLR/releases). Each release provides three assets:

- **`CombatLR-Firmware-vX.Y.Z-flash.zip`** — factory installation package for a new or unprovisioned ESP32-S3. Extract the ZIP, connect the board over USB, open a Command Prompt in the extracted folder and run `flash.bat COMx`, replacing `COMx` with the board's serial port (for example `COM5`). Python 3 is required; the script installs the pinned esptool version and writes the bootloader, partition table, firmware and LittleFS image at the offsets for the supplied 16 MB partition layout.
- **`CombatLR-Firmware-vX.Y.Z.bin`** — firmware application image for updating an existing CombatLR device. Use the normal firmware update/OTA process. It does not replace the filesystem.
- **`CombatLR-Filesystem-vX.Y.Z.bin`** — standalone LittleFS image, intended for factory provisioning or deliberate filesystem recovery. Its partition begins at `0xA50000` in the current partition table.

**Important:** Do not flash the filesystem image during a normal firmware upgrade. It replaces the contents of LittleFS, including device files and configuration. The factory ZIP is intended for a new/unprovisioned board and overwrites the existing application and filesystem.

The factory package uses the following flash layout from `Firmware/partitions.csv`:

| Image | Flash offset |
| --- | ---: |
| Second-stage bootloader | `0x0000` |
| Partition table | `0x8000` |
| Initial OTA data (if included) | `0xE000` |
| Firmware application | `0x10000` |
| LittleFS filesystem | `0xA50000` |

### Device configuration and credentials

The firmware configuration file is `Firmware/data/system.json`. It contains non-secret device settings such as team/player IDs, friendly-fire behaviour and GPS settings. Wi-Fi network credentials and FTP login details are stored separately in ESP32 NVS and are not written to `system.json`.

On upgrade, firmware imports credentials from the legacy `system.json` into NVS before removing the credential fields from the file. If the NVS write fails, the legacy configuration is retained so the credentials are not lost. Keep the device powered while this first-boot migration runs.

A device with no Wi-Fi credentials enters network provisioning mode automatically. Provisioning can also be selected using the existing trigger/right-switch startup combination. The device creates a temporary access point named `CombatLR-XXXX`; a random WPA2 setup key for that provisioning session is shown on the device display. Connect to that access point and open `http://192.168.4.1` to configure up to eight Wi-Fi networks and the FTP login. Existing passwords are not sent back to the browser; leave a password field blank to retain the existing password for that network/account.

NVS separates secrets from the FTP-accessible LittleFS filesystem, but **NVS is not encrypted by this change**. Someone with physical access and suitable flash-reading equipment may still be able to recover stored credentials. ESP32 flash encryption and Secure Boot are separate hardening options, not enabled by this change. FTP itself should only be used on trusted networks.

## Mobile application

The MAUI project is in `CombatLR.mobile/`. Open `CombatLR.mobile.slnx` in a compatible Visual Studio installation. The project targets .NET 10 for Android and may include additional targets according to the operating system and installed workloads.

A command-line build can be attempted with the .NET SDK and required workloads installed:

```sh
dotnet build CombatLR.mobile/CombatLR.mobile.csproj
```

## Site-map calibration

The current map-building tool is `CombatlrMapBuilder/`. Its calibration uses four image control points, A, B, C and D, each associated with a GPS coordinate. The tool fits an affine transform between source-image pixels and local geographic east/north coordinates.

The selected playfield is exported as a **1280 × 960 RGB565 BMP** together with `map.json`. The JSON contains the source-image crop, playfield geographic coordinates, metres-per-pixel information and the four calibration reference points. Firmware consumes this metadata to relate map pixels to geographic positions. Orientation is derived from the calibration transform, the source map image should be pre-rotated to fit within a 4:3 image.

See [the CombatlrMapBuilder project guide](CombatlrMapBuilder/README.md) for tool-specific notes.

## Network ports

The current mobile and firmware source uses:

- **UDP 4210** for device discovery
- **TCP 4211** for commands
- **FTP 21** for file transfer. TLS only. TLSF is not currently supported. Note ESP32 wifi + FTP is only active during provisioning stage.

Keep mobile and firmware protocol definitions in sync when changing message fields, commands or identifier limits.

## GPS simulator

The `CombatLR_GpsSimulator/` project is a development utility for sending simulated NMEA GPS data to an ESP32 over a serial connection. See its [project guide](CombatLR_GpsSimulator/README.md) for usage details.

## Development workflow

For changes that cross the mobile/firmware boundary:

1. Inspect the relevant code on both sides of the protocol.
2. Agree the expected behaviour and edge cases.
3. Keep changes focused and preserve unrelated behaviour.
4. Build the affected project and run available tests.
5. Review the diff and verify hardware-dependent behaviour on real devices.

Do not assume that a successful desktop build verifies GPS reception, radio communication, infrared operation or other hardware-dependent behaviour.

## Reporting problems

Include the affected component, steps to reproduce, expected and actual behaviour, relevant logs, and whether the problem was reproduced on hardware. Do not include credentials, private keys, Wi-Fi passwords or other secrets.
