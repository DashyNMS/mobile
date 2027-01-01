<p align="center">
  <img src="docs/assets/readme/header.png" alt="DashyNMS logo surrounded by icons for network equipment" width="100%">
</p>

<p align="center">
  <strong>Your LibreNMS network, in your pocket.</strong><br>
  For iPhone and iPad, with Android to follow.
</p>

<p align="center">
  <a href="https://apps.apple.com/app/dashynms/id6761732613"><strong>Download</strong></a> ·
  <a href="https://dashynms.net/mobile/">Website</a> ·
  <a href="docs/guide/README.md">User guide</a> ·
  <a href="https://dashynms.net/mobile/privacy/">Privacy</a>
</p>

DashyNMS Mobile is an app for [LibreNMS](https://www.librenms.org/). Sign in once to see what's down, what's alerting and why, wherever you are. It puts your server's alerts, devices, graphs and logs on your phone, so you can work out what's wrong and act on it whether you're on call, on site or away from your desk.

It works with any LibreNMS server. For your computer, there's [DashyNMS desktop](https://github.com/DashyNMS/desktop) for Windows, macOS and Linux.

![The DashyNMS dashboard on an iPad: alert and device counts, pinned sensors, a traffic graph, the event log and a list of alerts that need attention](docs/assets/readme/ipad-dashboard.png)

No server to hand? Choose **Try the demo** on the sign-in page to explore an example network.

## Know when something breaks

DashyNMS checks your server for new alerts and notifies you, with the number of open alerts on the app icon. Choose which severities and rules notify you, and set quiet hours. Home screen and lock screen widgets show the worst problems without opening the app. iOS decides how often background checks run, so keep a LibreNMS alert transport for anything that must page you at once.

Open an alert to see what triggered it, the rule behind it and how often it has happened before. Acknowledge it with a note so your team knows someone is on it. On LibreNMS 26.10 and later, DashyNMS groups faults by device and rule.

<p align="center">
  <img src="docs/guide/images/alerts.png" alt="Alerts list with critical, warning and acknowledged alerts, one with a note from the person who acknowledged it" width="250">&nbsp;
  <img src="docs/guide/images/alert-detail.png" alt="Alert detail for a sensor over its limit, with Acknowledge and Open device buttons and the rule that fired" width="250">
</p>

## Every device, in detail

Search your whole network by name, address, location or group. Open a device to see whether it's up, its uptime and availability, ping response, ports, sensors, graphs and neighbours. Pin the devices you check most and they stay at the top.

From the same page you can put a device into maintenance before you work on it, ask LibreNMS to rediscover it and see when that's done, or open an SSH or Telnet session.

<p align="center">
  <img src="docs/guide/images/devices.png" alt="Devices list with search, filters and pinned devices at the top" width="250">&nbsp;
  <img src="docs/guide/images/device-detail.png" alt="Device page for a core switch showing it is up, 99.991% availability, uptime, ports up and buttons for Rediscover, Maintenance, SSH and Telnet" width="250">
</p>

## See what happened on a graph

Outages, reboots, alerts and changes are marked under a device or port graph, so you can match a spike to its cause. Pinch to zoom in, step back through time or pick exact dates. LibreNMS 26.12 and later can also compare traffic with the previous period.

<p align="center">
  <img src="docs/guide/images/port-graph.png" alt="Port traffic graph with event markers beneath it" width="250">
</p>

## Know which firmware needs patching

DashyNMS can compare your devices' firmware with the US National Vulnerability Database and show which published CVEs may affect them, including the ones attackers are known to be using. Checks are off until you turn them on. The [user guide](docs/guide/how-to/vulnerabilities.md) explains what they send.

<p align="center">
  <img src="docs/guide/images/vulnerabilities.png" alt="Vulnerabilities: possible matches across the network, with severity and the devices affected" width="250">
</p>

## Find anything on the network

Give Network Search an IP address, MAC address or name. It shows the switch port the address is plugged into, the routers that know it and any conflicts, and you can share the results as CSV.

<p align="center">
  <img src="docs/guide/images/network-search.png" alt="Network Search for 192.0.2.10 showing the device, its location and the switch ports it connects to" width="250">
</p>

## See how it connects

A site map and a network map show where devices are and how they connect. Health brings temperature, optical power, fan and signal readings from across the network into one view, with the limit that set each status and the optics closest to their limits first.

<p align="center">
  <img src="docs/guide/images/network-map.png" alt="The network map, drawn from each device's neighbours" width="250">&nbsp;
  <img src="docs/guide/images/health.png" alt="Health page listing optical power readings, with the one past its limit first" width="250">
</p>

## All your logs in one place

Read the LibreNMS event log and alert log for your whole network, and search your Graylog messages if you use Graylog. Filter them, or turn on **Auto-refresh** to keep them up to date.

<p align="center">
  <img src="docs/guide/images/logs.png" alt="Event log for the whole network with daily headings and filters" width="250">
</p>

## Ask about your network

On an iPhone or iPad with Apple Intelligence and iOS or iPadOS 26 or later, ask a question such as "Which devices are unreachable?" Apple Intelligence answers on the device, using read-only lookups against your server, so it can look but can't change anything. Save chats and share them as Markdown or PDF.

Swipe or press and hold a device, port, alert or log line to ask about it, or have a graph explained. Read more in the [Intelligence guide](docs/guide/how-to/intelligence.md).

<p align="center">
  <img src="docs/guide/images/intelligence.png" alt="Intelligence answering which devices are down with three devices and their locations" width="250">&nbsp;
  <img src="docs/guide/images/intelligence-ask.png" alt="Intelligence with a log line above the question box and two suggested questions" width="250">
</p>

## And more

- **A dashboard you arrange.** Put open alerts, devices that are down, pinned sensors, traffic graphs and the latest log entries on one screen, in your order.
- **Configuration backups.** With Unimus, see which devices aren't backed up, what changed, and how one device differs from another.
- **Works without a signal.** With no signal or the VPN down, the app opens to what it last saw, marked with the time it was updated, and catches up when your server answers.
- **Help built in.** The full [user guide](docs/guide/README.md) works offline inside the app, under **Settings**.
- **Made for iPhone and iPad.** Dark or light, with side-by-side layouts on iPad and wider screens.

## Private by design

DashyNMS talks to your own LibreNMS server. It contacts Graylog and Unimus only if you set them up, and vulnerability databases only if you turn on firmware checks, which send vendor, product and firmware versions but never device names, addresses or tokens. There's no DashyNMS account, no advertising and no tracking.

Your API token stays in your phone's keychain and goes only to your server. Intelligence runs on your device, so your questions and network data don't go to DashyNMS or to a third-party AI service. Error reports and usage data are off until you turn them on, and never include your server, device names, addresses or tokens. Read the [privacy notes](PRIVACY.md) or the full [privacy policy](https://dashynms.net/mobile/privacy/).

## Download

- **iPhone and iPad**: get DashyNMS from the [App Store](https://apps.apple.com/app/dashynms/id6761732613).
- **Android**: coming later. Test builds are on [GitHub Releases](https://github.com/DashyNMS/mobile/releases).

## What you need

- An iPhone or iPad with iOS or iPadOS 15 or later.
- A LibreNMS server your phone can reach, over your network or a VPN, and an account on it with API access.

## Sign in

Open DashyNMS, enter your server's address and choose **Sign in with LibreNMS**. You sign in on your server's own page, and DashyNMS creates its API token for you. This needs LibreNMS 26.4 or later and an https address.

You can use an API token instead. If you can't create one, your LibreNMS administrator can make one for you.

Already use DashyNMS desktop? Scan the QR code it shows, and the phone signs in as your computer does. [Getting started](docs/guide/getting-started.md) walks through each way in.

## Help and feedback

Found a bug or have an idea? [Open an issue](https://github.com/DashyNMS/mobile/issues). For common problems, such as a server the app can't reach, missing notifications or empty widgets, see the [support page](https://dashynms.net/mobile/support/).

Enjoying DashyNMS? You can [buy me a coffee](https://buymeacoffee.com/thomaspickup) to support its development.

## Contributing and accessibility

DashyNMS Mobile is a .NET MAUI app built on the [DashyNMS.Core](https://github.com/DashyNMS/core) package. The [developer guide](docs/DEVELOPMENT.md) explains how to build and test it; restoring packages needs a GitHub Packages token with `read:packages`. Mobile versions are independent of Core and desktop.

See [CONTRIBUTING.md](CONTRIBUTING.md) to report problems, propose changes and validate them, and [ACCESSIBILITY.md](ACCESSIBILITY.md) for known barriers and supported environments. Everyone taking part follows [the code of conduct](CODE_OF_CONDUCT.md). Report vulnerabilities privately as described in [SECURITY.md](SECURITY.md).

---

<sub>DashyNMS isn't affiliated with LibreNMS. LibreNMS is a trademark of its respective owners.<br>
Project-owned code and assets are MIT licensed; see [LICENSE](LICENSE) and [notices](NOTICES.md).</sub>
