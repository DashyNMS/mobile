# 2.1.0

## New
- **Interactive graphs.** Pinch to zoom, drag to pan, or pick the exact times you want. On LibreNMS 26.12 and later you can compare traffic with the previous period. {devices}
- **Events on graphs.** Markers under each graph show outages, reboots, alerts and interface or sensor changes from the same period. You can add events from Graylog and Unimus. {devices}
- **Firmware vulnerabilities.** See which published vulnerabilities may affect your devices' firmware, get notified about new ones and add a dashboard card. Checks are off until you turn them on in More → Vulnerabilities. {devices}
- **Transceivers.** On LibreNMS 26.12 and later, Device Details lists each device's optics with their light levels, temperature and voltage. {devices}
- **Optics close to their limits.** Health → dBm puts the readings closest to their limits first. Add the At-risk optics card to see them on your dashboard. {health}
- **Discarded packets and PoE.** Open a port to see the packets it discarded at the last poll and, where LibreNMS records it, a graph of its PoE power. Switch PoE budgets are in Device Details → Resources and on a new dashboard card. {devices}
- **More to ask Intelligence.** On iPhones and iPads with Apple Intelligence, ask which devices a CVE affects, which optics are closest to their limits or whether a port is discarding packets. {intelligence}

## Improved
- **Dashboard and Device Details.** Cards fit together without large gaps on iPad and iPhone Duo. Device Details puts the most useful facts first and summarises each section. {dashboard}
- **More tab.** Every page is a tile with a short description. Tap the pin in its corner to add it to the tab bar. {dashboard}
- **Support.** Settings → About links to the support pages at dashynms.net. {settings}

## Fixed
- **Intelligence.** Answers now look things up before replying, so they are much less likely to include made-up figures. {intelligence}
