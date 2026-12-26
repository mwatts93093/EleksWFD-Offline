# EleksWFD Offline

An independent Windows companion for the EleksMaker EleksWFD2 desk clock.
Display live CPU, GPU and RAM utilization, synchronize local date/time without
device NTP, and upload custom 7×7 animations. No vendor GUI, update service,
login, social feeds, cloud discovery, or firmware replacement is required.

## What works

| Feature | Status |
| --- | --- |
| WFD2 local WebSocket telemetry | Verified on firmware v2.3.06 / web v2.0.7 |
| AMD GPU usage | Native ADL tested on RX 9070 XT; Windows GPU Engine fallback |
| Automatic Windows service | Verified with the least-privilege LocalService account |
| Offline time set / periodic sync | Physically verified, optional |
| Custom 7×7 matrix animations | Upload and original-animation backup verified |
| NOAA weather on the matrix | Optional experimental workflow; not required or installed by default |
| Dedicated weather lights sourced from NOAA | Not implemented |
| Legacy original WFD1 | Separate historical USB implementation; not validated on WFD2 |

The WFD2 connects over the local network, even if its USB cable only provides
power. The user should reserve a stable private IPv4 address for the clock
and deny its WAN access. See [security and network isolation](docs/SECURITY.md).

## Requirements

- Windows 10/11 x64 with the .NET Framework 4.x C# compiler included in Windows.
- Windows PowerShell; administrator privileges only for service/firewall/task
  installation or removal.
- WFD2 configured on a local Wi-Fi network and reachable from the PC.
- For AMD ADL, the normal AMD graphics driver; no extra GPU utility required.

## Build and test

Open Windows PowerShell in the repository and run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Build.ps1
```

The build creates the WFD2 monitor, matrix tool, independent NOAA fetcher,
and legacy WFD1 monitor. Every executable runs its self-test. The binaries
are intentionally ignored in Git; no downloaded vendor binary is needed.

## WFD2 quick start

Use the clock's **actual verified LAN address** and the name of your GPU.
The private address below is an example, not a default device address.

```powershell
.\EleksWFD2Offline.exe --gpu-probe --gpu "RX 9070 XT"
.\EleksWFD2Offline.exe --demo --ip 192.168.1.50
.\EleksWFD2Offline.exe --once --ip 192.168.1.50 --gpu "RX 9070 XT"
```

The demo sends fixed CPU/GPU/RAM percentages of 25/50/75; check the display.
The actual reading test uses Windows CPU/RAM APIs and the selected GPU. The
GPU sampler prefers AMD ADL, then falls back to Windows GPU engine counters.
Use `--gpu-backend adl` or `--gpu-backend pdh` to explicitly select a backend.

### Install the automatic monitor

In an elevated Windows PowerShell window:

```powershell
powershell.exe -ExecutionPolicy Bypass -File .\Install-WFD2Service.ps1 -ClockIP 192.168.1.50 -Gpu "RX 9070 XT"
```

The installer tests local telemetry, installs the monitor under Program Files,
creates per-executable firewall rules, and starts it under LocalService. It
enables Automatic startup only after observing a live telemetry send.
The monitor normally updates every 1.5 seconds and reconnects after failures.
It does not change the global firewall policy.

Inspect status:

```powershell
Get-Service EleksWFD2Offline
Get-Content "$env:ProgramData\EleksWFD2Offline\monitor.log" -Tail 15
Get-NetFirewallRule -Group 'EleksWFD2 Offline' |
    Format-Table Name, Enabled, Direction, Action
```

### Optional clock synchronization

The clock uses the local Windows clock, including the current UTC offset.
The stock manual-set command requests that the device's own NTP be off;
it does not modify Windows Time service settings. First test the display:

```powershell
.\EleksWFD2Offline.exe --sync-clock --ip 192.168.1.50
```

If its date, weekday and time are correct, enable synchronization in the
existing running service (elevated):

```powershell
powershell.exe -ExecutionPolicy Bypass -File .\Enable-WFD2TimeSync.ps1 -ClockSyncMinutes 360
```

This updates the service in place, checking its firewall boundary, preserving
its account, existing arguments, and startup type, and backing up the old
executable for rollback. The new monitor sends time at startup, every six
hours by default, after qualifying reconnects, and on local UTC-offset changes.
For a fresh install, use `-ClockSyncMinutes 360` on the service installer.
An interval of zero disables periodic time writes. Verify Windows has a
correct time source with `w32tm /query /status`.

## Imperial Vigil — original custom animation

A 51-frame 7×7 monochrome sequence with a power-armored helmet, trench
sentinel gas mask, and skull; gradual scan wipes, brief lens pulses and
blackouts. Original artwork inspired by grimdark science-fiction themes,
not a copied game asset, logo, or official Warhammer product.

The file `imperial-vigil.json` is a ready-to-import WFD2 animation. To
regenerate it from its seven-row pixel patterns, run
`New-ImperialVigil.ps1 -Output <new-file.json>`. Exporting does not contact
the device.

The matrix tool can read the existing animation, including its original on/off
state and speed. Keep this backup private and do not overwrite it:

```powershell
New-Item -ItemType Directory -Path .local -Force
.\EleksWFD2Matrix.exe --backup --ip 192.168.1.50 --backup-file .\.local\wfd2-original-grid.json
.\EleksWFD2Matrix.exe --apply-animation --ip 192.168.1.50 --backup-file .\.local\wfd2-original-grid.json --animation-file .\imperial-vigil.json
```

The upload uses only the local WebSocket and the stock animation packet
sequence. It replaces the stored matrix animation and enables the matrix.
It does not alter the telemetry service. Physically confirm the resulting
display. Once applied, the clock loops the animation independently; no
animation process needs to run on Windows.

Restore the original:

```powershell
.\EleksWFD2Matrix.exe --restore --ip 192.168.1.50 --backup-file .\.local\wfd2-original-grid.json
```

If the original grid cannot be fully read, the backup/upload tool aborts
before writing anything. The local WFD2 web UI can also import/export
animation JSON without using the cloud workshop.

## Optional NOAA weather matrix

This is **disabled by default** and is not necessary for the monitor or animation.
The PC can fetch US National Weather Service observations and translate them into
matrix temperature glyphs and icons. There is no verified direct NOAA write
to the clock's dedicated weather indicators. No DNS overriding or firmware
flashing is attempted.

```powershell
.\EleksWFDWeather.exe --probe --station KSEA --fallback KBFI
.\EleksWFD2Matrix.exe --demo --ip 192.168.1.50 --backup-file .\.local\wfd2-original-grid.json
```

Use appropriate station identifiers for your area (KSEA and KBFI are
examples). The matrix demo uses fixed 54°F/cloudy values and replaces the
matrix animation only after backing it up. If a backup already exists,
preserve it; do not create an "original" backup of a previous demo.
The optional task installer requires confirmation of the physical demo:

```powershell
powershell.exe -ExecutionPolicy Bypass -File .\Install-WFD2WeatherMatrix.ps1 -ClockIP 192.168.1.50 -BackupFile .\.local\wfd2-original-grid.json -Station KSEA -Fallback KBFI -IntervalMinutes 120
```

It schedules a separate LocalService task, validates observations, and
only uploads if the rounded temperature or condition changes. Updates
are conservative (2 hours by default, minimum 110 minutes between
automatic uploads) since firmware storage/wear behavior is unverified.
The task may display an unavailable symbol instead of stale data when the
PC is running. If powered independently while the PC is off, the clock
can retain its last uploaded animation; never use it for safety-critical
weather alerts. **The complete live NOAA scheduled-task workflow has not
been physically validated.** The frame encoder, fixed demo, and stale
observation checks were tested.

Do not run this task while using Imperial Vigil or another custom animation
you want to preserve. It replaces the matrix content.

## Removal and what stays on the PC

Normal operation requires only the installed monitor
`%ProgramFiles%\EleksWFD2Offline\EleksWFD2Offline.exe`, its Windows
service registration and firewall rules, and the writable log directory
`%ProgramData%\EleksWFD2Offline`. If optional NOAA matrix weather was
installed, keep its Program Files weather subdirectory, scheduled task,
cache, and firewall rules as well.

Keep the private original-grid backup somewhere safe to restore it.
Source files, build outputs in the checkout, old ZIPs, original vendor
packages, and downloaded vendor tools are **not runtime dependencies**.

To uninstall:

```powershell
powershell.exe -ExecutionPolicy Bypass -File .\Uninstall-WFD2WeatherMatrix.ps1
powershell.exe -ExecutionPolicy Bypass -File .\Uninstall-WFD2Service.ps1
```

The scripts leave vendor protections and backups/logs in place. They do
not erase device firmware or remove unrelated Windows configuration.

## Additional documents

- [Protocol notes](docs/PROTOCOL.md)
- [Security and network isolation](docs/SECURITY.md)
- [Legacy WFD1 tools](docs/LEGACY-WFD1.md)

This project is independently developed and unaffiliated with EleksMaker.
