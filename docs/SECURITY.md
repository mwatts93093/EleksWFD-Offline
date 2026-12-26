# Security and network isolation

## Intended data flows

- WFD2 monitor and matrix writer: explicit verified private IPv4, TCP 80, local WebSocket only.
- Optional NOAA fetcher: fixed HTTPS NWS host `api.weather.gov`, selected station
  paths, no redirects or vendor requests; validates temperature, condition and
  observation age before writing a local cache.
- Windows time synchronization: the monitor reads Windows local time, not
  Internet NTP directly.

The monitor installer creates application-specific firewall rules blocking
other IPv4 destinations, IPv6 destinations, UDP, and other TCP ports, and
an allow rule restricted to the clock. The local firewall must remain
enabled. Policies outside these scripts can override/affect connectivity;
rule installation and a live send do not constitute a packet-level security
audit. Existing stock vendor executable paths can also be given inbound
and outbound blocks. If an executable is relocated, its old path rule does
not protect the new path.

## Device isolation

Configure the clock on a dedicated trusted IoT network where possible.
Reserve its address with DHCP, deny its WAN access (IPv4 and IPv6), and
permit only the PC's necessary local traffic. Do not expose TCP 80 to
the Internet. The device's own Wi-Fi firmware is independent of PC
firewall rules. Its local WebSocket is plaintext and not demonstrably
authenticated, and configuration responses can contain credentials.

The replacement does not prove the stock device or stock software is safe.
Static inspection of the stock companion found remote update and online
content features; actual traffic was not exhaustively captured. The
replacement avoids those functions rather than attempting to modify the
vendor executable or firmware.

## Data and repository hygiene

Keep device-specific captures, original animation backups, Wi-Fi credentials,
weather API keys, logs, vendor packages and extracted assemblies out of Git.
The original animation backup is deliberately ignored. The committed animation
is independently generated original artwork. Build all binaries from the
included source. No vendor application or firmware is distributed.
