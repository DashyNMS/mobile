# Review firmware vulnerabilities

Check your LibreNMS devices for potential CVEs against NIST's National Vulnerability Database (NVD) and CISA's Known Exploited Vulnerabilities (KEV) catalogue, from the fleet **Vulnerabilities** view or inside any device's **Vulnerabilities** section.

![Fleet Vulnerabilities screen showing severity tiles and matched CVEs](../images/vulnerabilities.png)

## Enable vulnerability checks

Vulnerability checks are off by default. Open **More → Vulnerabilities** (you can pin it to the tab bar) or **Device Details → Vulnerabilities** to read the disclosure:

- Mapped vendor, product and firmware versions are sent directly from your phone to NVD; NVD and CISA also see your connection's public IP address.
- Device names, IP addresses, locations and LibreNMS API tokens never leave your device. Matching runs locally against cached NVD and KEV data.
- Consent applies only to vulnerability checks for the active LibreNMS connection. Cached results stay scoped to that account and server, and disabling clears them immediately.

Tap **Enable vulnerability checks** to start, or **Not now** to keep checks off. If checks can't be turned on, an error appears under the buttons and checks stay off. Try again, or share diagnostics from **Settings** if it keeps happening.

While a scan or manual refresh is running, both **Vulnerabilities** and **Device Details → Vulnerabilities** display a live progress counter reporting how many distinct firmware versions have been checked and which product/version or CISA KEV phase is active.

## Filter, inspect and export

- **Severity tiles:** Tap **Critical**, **High**, **Medium** or **Low** at the top to include or exclude each severity.
- **Sort & filter:** Open the filter sheet to filter by **KEV only**, **Uncertain only**, **New in 7 days** (first matched on this phone in the last seven days), **Manufacturer**, **OS** or **Location**, change the sort order, export the currently filtered rows as a safe CSV via the system share sheet, or disable checks.
- **Finding details:** Tap any row to view the installed firmware, applicable version range, CVSS score, publication date, match confidence, data freshness, CVE summary and a link to the NVD advisory. Uncertain matches and stale offline data are labelled clearly so they are never confused with confirmed current matches.

The first results on a phone are dated from when their data was last downloaded, because the app can't tell how long those matches existed before. They can all count as new for the first week.

To keep an eye on the results, add a [Vulnerabilities card](dashboard.md#choose-what-a-vulnerabilities-card-shows) to your dashboard. A severity set by the card is the only tile left on, and its other filters are named under the tiles; **Clear** shows everything again.

## Ask Intelligence about the results

On iPhones and iPads with [Intelligence](intelligence.md#ask-about-firmware-vulnerabilities) turned on, ask questions such as "Which devices does CVE-2026-12345 affect?" It answers from the results on this screen.

## Unsupported device types and custom definitions

The built-in definitions cover 167 LibreNMS operating systems. Tap **Coverage** on the Vulnerabilities screen (or view the breakdown shown when no devices can be assessed) to see:

- Each unsupported LibreNMS OS with its device count.
- Devices with a **Missing firmware version**.
- Devices with **Uncertain matches**.

Tap any row to open **Devices** filtered to those devices.

To update OS mappings or add custom local overrides, open **Settings → Vulnerability definitions**. The bundled baseline works offline; enable **Automatic updates** to refresh from the official repository (or your own public HTTPS repository), or point to a local JSON overrides file.

## Opt-in advisory notifications

Open **Settings → Notifications** and turn on **Notify on new advisories** to receive local notifications when a refresh finds a newly matched CVE:

- Initial enable and repeated refreshes stay quiet; each new match alerts once.
- Choose a **Minimum severity** (Critical only, High & Critical, Medium & above, or All severities) and optionally restrict alerts to **CISA KEV only**.
- Notifications reuse existing refresh opportunities (no separate push service is used; background timing depends on iOS or Android) and honour quiet hours, system notification permissions and lock-screen privacy.
- Tapping an advisory notification opens the affected device's Vulnerabilities view only when the matching account is signed in; switching accounts never opens another account's device.
