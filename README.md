<p align="center">
  <img src="docs/assets/readme/header.png" alt="DashyNMS logo surrounded by icons for network equipment" width="100%">
</p>

<h1 align="center">DashyNMS Mobile</h1>

<p align="center">
  <strong>Your LibreNMS network, in your pocket.</strong><br>
  For iPhone and iPad, with Android to follow.
</p>

<p align="center">
  <a href="https://apps.apple.com/app/dashynms/id6761732613">App Store</a> ·
  <a href="https://dashynms.net/mobile/">Website</a> ·
  <a href="docs/guide/README.md">User guide</a> ·
  <a href="https://dashynms.net/mobile/support/">Help and support</a> ·
  <a href="https://dashynms.net/mobile/privacy/">Privacy policy</a>
</p>

<p align="center">
  <img src="docs/assets/readme/ipad-dashboard.png" alt="DashyNMS on iPad in dark mode. The dashboard shows alert and device counts, pinned sensors, a traffic graph the event log and a list of alerts that need attention." width="840">
</p>

See what's down, what's alerting and why, wherever you are. DashyNMS Mobile connects to your [LibreNMS](https://www.librenms.org/) server and puts its alerts, devices, graphs and logs on your phone, so you can work out what's wrong and act on it whether you're on call, on site or away from your desk.

It's the companion to [DashyNMS desktop](https://github.com/DashyNMS/desktop) and works with any LibreNMS server. Want a look first? Open the app and choose **Try the demo** to explore an example network without connecting anything.

## What you can do

**Find out why an alert fired.** Open an alert to see what triggered it, the rule behind it and how often it has happened before. Acknowledge it with a note so your team knows someone is on it. On LibreNMS 26.10 and later, DashyNMS groups faults by device and rule.

**Start from a dashboard you arrange.** Open alerts, devices that are down, pinned sensors, traffic graphs and the latest log entries sit on one screen. Choose the cards you want and put them in your order.

**Look up any device.** Search by name, address, location or group. Each device shows whether it's up, its uptime and availability, ping response, ports, sensors, graphs and neighbours. Pin the devices you check most so they stay at the top.

**See what happened on a graph.** Zoom into a device or port graph and see the outages, reboots, alerts and changes from the same period underneath it. LibreNMS 26.12 and later can also compare traffic with the previous period.

**Act from where you are.** Put a device into maintenance before you work on it, ask LibreNMS to rediscover it, or open an SSH or Telnet session from the device page.

<p align="center">
  <img src="docs/guide/images/alerts.png" alt="Alerts list with critical, warning and acknowledged alerts, one with a note from the person who acknowledged it" width="250">&nbsp;
  <img src="docs/guide/images/alert-detail.png" alt="Alert detail for a sensor over its limit, with Acknowledge and Open device buttons and the rule that fired" width="250">&nbsp;
  <img src="docs/guide/images/device-detail.png" alt="Device page for a core switch showing it is up, 99.991% availability, uptime, ports up and buttons for Rediscover, Maintenance, SSH and Telnet" width="250">
</p>

**Ask about your network.** On an iPhone or iPad with Apple Intelligence and iOS or iPadOS 26 or later, ask a question such as "Which devices are unreachable?" Apple Intelligence answers on the device, using read-only lookups against your server. Save chats, share them as Markdown or PDF, and start a new chat from any device, alert, sensor or port.

**Trace an address to a switch port.** Give Network Search an IP address, MAC address or name. It shows the switch port the address is plugged into, the routers that know it and any conflicts, and you can share the results as CSV.

**Check firmware for known vulnerabilities.** See which published CVEs may affect the firmware on your devices and which of them attackers are known to be using. Checks are off until you turn them on.

**Check health, maps and logs.** Temperature, optical power, fan and signal readings show the limit that set their status, and the optics closest to their limits come first. A site map and a network map show where devices are and how they connect. Read the event and alert logs, plus Graylog messages and Unimus configuration backups if you set those up.

<p align="center">
  <img src="docs/guide/images/intelligence.png" alt="Intelligence answering which devices are down with three devices and their locations" width="250">&nbsp;
  <img src="docs/guide/images/network-search.png" alt="Network Search for 192.0.2.10 showing the device, its location and the switch ports it connects to" width="250">&nbsp;
  <img src="docs/guide/images/health.png" alt="Health page listing optical power readings, with the one past its limit first" width="250">
</p>

**Hear about new alerts.** DashyNMS checks your server for new alerts and notifies you, with the number of open alerts on the app icon. Choose which severities and rules notify you, and set quiet hours. Home screen and lock screen widgets show the worst problems without opening the app. iOS decides how often background checks run, so keep a LibreNMS alert transport for anything that must page you at once.

**Keep working without a signal.** With no signal or the VPN down, the app opens to what it last saw, marked with the time it was updated, and catches up when your server answers. The user guide is built into the app and works offline too.

**Use it on iPhone and iPad.** It comes in dark and light mode, and iPad and wider screens get side-by-side layouts.

## Private by design

DashyNMS connects straight to your own LibreNMS server, and to Graylog and Unimus if you add them. There's no DashyNMS account, no advertising and no tracking.

- Your API token stays in your phone's keychain and goes only to your server.
- Intelligence runs on your device with Apple Intelligence. Your questions and network data don't go to DashyNMS or to a third-party AI service.
- Vulnerability checks are off unless you turn them on. They send vendor, product and firmware versions from your phone to the US National Vulnerability Database, never device names, addresses or tokens.
- Error reports and usage data are off unless you turn them on, and never include your server, device names, addresses or tokens.

Read the [privacy summary](PRIVACY.md) or the full [privacy policy](https://dashynms.net/mobile/privacy/).

## Get started

1. **Install the app.** On iPhone and iPad, get it from the [App Store](https://apps.apple.com/app/dashynms/id6761732613). It needs iOS or iPadOS 15 or later. Android is coming later, and test builds are on [GitHub Releases](https://github.com/DashyNMS/mobile/releases).
2. **Try the demo, or sign in.** Choose **Try the demo** to look round an example network, or enter your server's address and sign in.

To sign in you need a LibreNMS server your phone can reach, over your network or a VPN, and an account with API access. There are three ways in:

- **Sign in with LibreNMS** opens your server's own sign-in page and creates a token for the phone. It needs an `https` address and LibreNMS 26.4 or later.
- **Use an API token** if you already have one. If you can't create one, your LibreNMS administrator can.
- **Scan the QR code** that DashyNMS desktop shows, and the phone signs in as your computer does.

[Getting started](docs/guide/getting-started.md) walks through each one.

## Help and feedback

- The [user guide](docs/guide/README.md) covers signing in, alerts, devices, notifications, widgets and Intelligence. It's in the app too, under Settings.
- The [support page](https://dashynms.net/mobile/support/) answers common problems, such as a server the app can't reach, self-signed certificates, missing notifications and empty widgets.
- Found a bug or have an idea? [Open an issue](https://github.com/DashyNMS/mobile/issues).
- Enjoying DashyNMS? You can [buy me a coffee](https://buymeacoffee.com/thomaspickup) to support its development.

## Contributing

DashyNMS Mobile is a .NET MAUI app built on the [DashyNMS.Core](https://github.com/DashyNMS/core) package. The [developer guide](docs/DEVELOPMENT.md) explains how to build and test it; restoring packages needs a GitHub Packages token with `read:packages`. Mobile versions are independent of Core and desktop.

See [CONTRIBUTING.md](CONTRIBUTING.md) for reports, proposed changes and validation, [ACCESSIBILITY.md](ACCESSIBILITY.md) for barriers and supported environments, and the [code of conduct](CODE_OF_CONDUCT.md). Report security problems privately as [SECURITY.md](SECURITY.md) describes.

---

<sub>DashyNMS isn't affiliated with LibreNMS. LibreNMS is a trademark of its respective owners.<br>
Project-owned code and assets are MIT licensed; see [LICENSE](LICENSE) and [notices](NOTICES.md).</sub>
