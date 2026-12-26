# WFD2 local protocol notes

Observed from the stock local web interface (firmware v2.3.06, web v2.0.7)
and static examination of the EM NEXUS companion; verified through local
device tests where stated. Vendor source, firmware, and extracted binaries
are not included. This is an independent implementation of observed
interoperability behavior.

## Transport

`ws://<private-ip>/ws`, text JSON, TCP port 80. The replacement accepts only
an explicit canonical RFC1918 IPv4 target and disables proxy use. No
broadcast discovery or vendor endpoints are called.

| API | Purpose | Verification |
| --- | --- | --- |
| 20 | Request settings | Read-only probe; reply 21 |
| 21 | Request stored grid animation | Read-only, reply GRID_DATA packages |
| 35 | Set local time | Physically verified |
| 36 | Upload matrix animation packages | Physically verified with demo |
| 37 | Grid enabled flag | Physically verified with demo |
| 101 | Telemetry | Physically verified |

Settings replies can include Wi-Fi credentials and provider API keys.
Tools discard unrelated replies and never save raw configuration.

Telemetry API 101 fields, all hardware percentages rounded to string integers:

- `EM_SYS_DATA1`: CPU percent
- `EM_SYS_DATA2`: GPU percent
- `EM_SYS_DATA3`: RAM percent
- `EM_SYS_DATA4`: CPU name
- `EM_SYS_DATA5`: GPU name

Clock set API 35 sends integer local calendar fields `SYNC_YEAR`,
`SYNC_MONTH`, `SYNC_DATA` (day of month), `SYNC_HOUR`, `SYNC_MINUTE`,
`SYNC_SECOND`, `SYNC_WDAY` (Sunday=0). The observed web UI manual command
sets `NTP_ONOFF=0` and `NTP_UTC=8`; preserve these values rather than
guessing firmware timezone semantics. Local Windows calendar fields are
used, not UTC. The NTP configuration API 32 has enable/timezone/format,
but no observed custom NTP hostname.

## Grid animation

Each 7×7 binary frame is seven rows, each encoded as two uppercase hex
digits representing seven bits (0x00–0x7F). The row's leftmost pixel is the
most significant of its seven bits. A WFD2 exported animation has numeric
`EM_API=36`, `GRID_FRAME` (1–150), `GRID_SPEED` (1–9), `GRID_ONOFF`
(0 or 1), and `F1` through `F150` (unused frames padded with zeroes).

The stock UI sends three packages, each with `EM_API:36`, `PACKAGE`
1–3, total `GRID_FRAME`, `GRID_SPEED`, and local fields `F1`–`F50`.
Packages are separated by approximately 100 ms. About 300 ms after the
third package, a separate API 37 sets `GRID_ONOFF`. The fixed matrix demo
and read/backup were verified on the tested device. The new original
Imperial Vigil artwork uses that transport.

Backup requests API 20 to obtain the on/off flag, then API 21 to obtain
`GRID_DATA` packages. Speed, frame count and frame validity are checked
before storing only animation data. A missing or incomplete backup
prevents the initial demo write.

## Weather

Observed API 23 changes stock weather/provider location, key, and enable
settings; no direct raw temperature/condition injection or arbitrary
server URL was found. API 24 requests weather. The browser recognizes
provider-style weather responses, which does not establish a device
weather-write command. The optional NOAA host fetcher uses the stock
matrix animation transport instead. No unknown API commands are guessed.

NOAA documentation: https://www.weather.gov/documentation/services-web-api

AMD ADL documentation: https://github.com/GPUOpen-LibrariesAndSDKs/display-library
