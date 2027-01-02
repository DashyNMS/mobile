# Product

<!-- impeccable:product-schema 1 -->

## Platform

adaptive

## Users

- **Primary:** Network engineers and sysadmins running LibreNMS who need to triage outages, investigate alerts, and inspect network equipment while on call, on site, or away from their desk.
- **Secondary:** Homelab and self-hosted operators running LibreNMS.

## Product Purpose

DashyNMS Mobile puts a user's LibreNMS network in their pocket as the mobile companion to DashyNMS Desktop. It lets operators know immediately when something breaks, see what is down or alerting and why, inspect the full breadth of LibreNMS monitoring data (devices, ports, graphs, sensors, maps, neighbours, logs, and network search), and take quick triage actions from a phone or tablet without needing a computer.

## Positioning

- **LibreNMS Web UI monitoring parity for mobile triage:** Brings the day-to-day diagnostic and monitoring capabilities of the LibreNMS Web UI to mobile, paired with fast on-the-go actions (acknowledge alerts with notes, schedule maintenance, rediscover devices, connect directly) and everyday device changes (add, edit, rename, delete), rather than full LibreNMS server administration.
- **On-device Intelligence parity:** Delivers DashyNMS Desktop's Intelligence assistant on iPhone and iPad in 2.0 using Apple Intelligence (on-device Foundation Models, plus optional Private Cloud Compute on iOS 27), backed by the shared DashyNMS Core instructions and MCP tool catalogue. ChatGPT and Android support come later.
- **Private and direct by design:** Connects directly to the user's own LibreNMS server (plus optional Graylog and Unimus instances) over their network or VPN using an API token stored in the device keychain. No DashyNMS account, cloud relay, advertising, or tracking.

## Operating Context

- Used on call, on site, or away from a desk over corporate networks or VPNs, often under time pressure during live incidents.
- Companion to DashyNMS Desktop and the LibreNMS Web UI; dashboards, pins, and settings are local to the device and not synced with desktop.
- Extends beyond the main app into iOS home screen and lock screen widgets (WidgetKit) and background alert check notifications with severity/rule filtering and quiet hours.
- Supports optional integrations with Graylog (log messages) and Unimus (configuration backups and diffs).
- Operates across iPhone, iPad, and foldable/multi-pose geometries (including iPhone Duo poses) in light and dark mode, with Android following in a later revision.

## Capabilities and Constraints

- **Platform rollout:** Built in .NET MAUI (`net11.0-ios` and `net11.0-android`) on top of pinned `DashyNMS.Core` and shared MCP tool packages. Release 2.0 ships for iPhone and iPad first; Android follows later, adapting to Android platform conventions.
- **Confirmed capabilities:** Customisable dashboard; alerts list, detail, acknowledgement with notes, and creating and changing alert rules and templates; background alert notifications and icon badge; home/lock screen widgets; device search, pinning, adding, editing, renaming and deleting, detail, sections, graphs, ports, sensors, and neighbours; creating and changing device groups and locations; maintenance scheduling and device rediscovery; site maps; event and alert logs; Network Search (IP, MAC, or name); Graylog log viewer; configuration backups from Unimus across every device, with comparison and on-demand backups; on-device Apple Intelligence chat (saved chats, Spotlight, Ask Intelligence, export, starter questions); bundled offline-searchable user guide.
- **Explicit scope boundaries (not on mobile / not in 27.1):** An alert rule's delays, repeats and operation, muting a rule, and deleting an alert template; adding several devices at once; custom maps; instant push alerts (notifications come from periodic background checks); Intelligence on Android; ChatGPT/other LLM providers and web search in Intelligence.
- **Privacy and telemetry:** Error reports and usage/performance diagnostics (via Sentry) are strictly opt-in, off by default, and must never contain server addresses, device or network names, IP addresses, tokens, passwords, readings, logs, or user input.
- **Data hygiene:** Never include real device names, hostnames, addresses, credentials, or identifiable network data in documentation, screenshots, issues, or fixtures; use `example.net` and documentation IP ranges.
- **Open / undecided:** Play Store release date and pricing/distribution terms. The iPhone and iPad app is on the App Store (https://apps.apple.com/app/dashynms/id6761732613); Android follows.

## Brand Commitments

- **Name and tagline:** DashyNMS Mobile — *"Your LibreNMS network, in your pocket."*
- **Affiliation:** DashyNMS is not affiliated with LibreNMS; LibreNMS is a trademark of its respective owners.
- **Voice and language:** British English (`en-GB`) in all user-facing text; clear, direct, honest operational copy (sentence-case headings, standard unit casing such as `dBm`).
- **Licensing:** MIT-licensed for project-owned code and assets (`LICENSE`, `NOTICES.md`).
- **Existing assets and links:** App icon and logo in `src/DashyNMS.Mobile/Resources/AppIcon/` and `src/DashyNMS.Mobile/Resources/Images/dashynms_logo.svg`; App Store listing at `https://apps.apple.com/app/dashynms/id6761732613`; website at `https://dashynms.net/mobile/`; privacy policy at `https://dashynms.net/mobile/privacy/`; support at `https://dashynms.net/mobile/support/`.

## Evidence on Hand

- User guide: `docs/guide/README.md` and `docs/guide/` (getting started, installation, 12 how-to guides, troubleshooting, privacy, and `docs/guide/reference/not-yet-on-mobile.md`).
- Privacy summary: `PRIVACY.md`.
- Accessibility statement: `ACCESSIBILITY.md`.
- Intelligence parity specification: `docs/INTELLIGENCE.md`.
- Existing iOS design documentation: `DESIGN.md`.
- **Absences not to fabricate:** No published customer testimonials, case studies, user counts, benchmarks, press quotes, or formal WCAG conformance audit results.

## Product Principles

- **Incident-first clarity:** Surface what is down, what is alerting, and why before anything else, with honest freshness, empty, and failure states.
- **Monitoring parity, focused actions:** Match the diagnostic breadth of the LibreNMS Web UI on mobile while keeping write actions focused on fast, safe triage.
- **Private and direct by default:** Require no account or cloud intermediary, store tokens in the OS keychain, and keep telemetry opt-in with zero network data leakage.
- **Adaptive native craft:** Respect each operating system's conventions, geometries, and capabilities (iOS first, Android adapting natively as it joins).
- **Shared truth across DashyNMS:** Stay aligned with DashyNMS Core, MCP tools, and Desktop Intelligence behaviour while honouring mobile hardware and context limits.

## Accessibility & Inclusion

- No formal accessibility conformance audit has been completed and the project does not claim WCAG conformance (`ACCESSIBILITY.md`).
- Accessibility barriers are triaged alongside other bugs via GitHub issues (`accessibility` label) or `support@dashynms.net`.
- Existing iOS implementation guidelines (`DESIGN.md`) require Dynamic Type support, at least 4.5:1 contrast for enabled normal-size text, and at least 3:1 non-text contrast for interactive boundaries without visible labels.
