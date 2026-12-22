# 2.1.0

## New
- **Interactive graphs.** Pinch to zoom, pan, select a range, pick custom local dates and times, step through history and compare traffic with the previous period on LibreNMS 26.12 and later, with an adaptive inspector layout sized to your screen. {devices}
- **Graph events.** Inspect LibreNMS alerts, outages, reboots and interface or sensor events directly beneath any graph, with optional Graylog and Unimus toggles, category filters and links to the related logs. {devices}
- **Transceivers and at-risk optics.** Inspect pluggable optics and lane-by-lane DDM readings on LibreNMS 26.12 devices, export filtered modules as CSV, and track optical readings closest to their limits in Health and the new At-risk optics dashboard card. {health}
- **Port discards and PoE budgets.** View on-demand inbound and outbound port discards beside Errors graphs, inspect per-port PoE history when collected, and monitor switch PoE budgets in Device Details → Resources and the new PoE budgets dashboard card. {devices}
- **Firmware vulnerabilities and advisory alerts.** Opt in under More → Vulnerabilities or Device Details → Vulnerabilities to match firmware locally against NVD and CISA KEV, inspect unsupported device types, configure custom definitions in Settings, export safe CSVs, receive opt-in local notifications for newly matched CVEs, and follow severity totals, new matches or coverage on a Vulnerabilities dashboard card. {devices}
- **Ask about firmware vulnerabilities.** On supported iPhones and iPads, ask Intelligence which devices a CVE affects, what to review first or which devices couldn't be assessed. {intelligence}
- **Ask about optics and dropped packets.** Ask Intelligence which optics are closest to their limits, which transceivers a switch has or whether a port is discarding packets. {intelligence}

## Improved
- **Adaptive dashboard, Device Details and More tab.** The dashboard and Device Details pack multi-column cards without gaps on iPhone Duo and iPad, adapt header actions, stat tiles and Device facts to your screen, and format device section cards as crisp scannable summaries; More now presents every destination in an adaptive launchpad tile grid with short descriptions and corner pin toggles. {dashboard}
- **Support.** About links to the support website at dashynms.net. Intelligence answer reports open an email to support@dashynms.net. {settings}
