<p align="center">
  <img src="https://dashynms.pckp.net/assets/img/favicon.svg" alt="" width="96" height="96">
</p>

<h1 align="center">DashyNMS Mobile</h1>

<p align="center">
  <strong>Your LibreNMS network, in your pocket.</strong><br>
  For iPhone and iPad, with Android to follow.
</p>

<p align="center">
  <a href="https://dashynms.pckp.net/mobile/">Website</a> ·
  <a href="https://dashynms.pckp.net/mobile/support/">Help and support</a> ·
  <a href="https://dashynms.pckp.net/mobile/privacy/">Privacy policy</a>
</p>

---

Know the moment something breaks. DashyNMS Mobile shows you what's down, what's alerting and why, so you can deal with it from wherever you are: on call, on site, or away from your desk.

It's the companion to [DashyNMS desktop](https://github.com/DashyNMS/desktop), and works with any [LibreNMS](https://www.librenms.org/) server.

## What you can do

**Know when something's wrong**
Get a notification when an alert fires or clears. The number of open alerts sits on the app icon, and home screen and lock screen widgets show the worst problems at a glance, without opening the app.

**See what matters first**
Your dashboard puts open alerts, devices that are down and the devices you care about on one screen. Choose which cards you see and put them in the order you like.

**Get to the bottom of it**
Tap any alert to see exactly why it fired, what its rule is looking for, and how often it's happened before. Acknowledge it with a note so your team knows you're on it.

**Every device, one tap away**
Search your whole network by name, address, location or group. Open a device to see whether it's up, how long it's been running, how quickly it responds, and its ports, sensors and neighbours. Pin the ones you check most so they're always at the top.

**Take action on the go**
Put a device into maintenance before you work on it, ask LibreNMS to check it again, or connect to it straight from the app.

**More when you need it**
A map of your sites, the event and alert logs, and temperature, power and signal readings from your equipment. Pin the pages you use most to the tab bar.

**Made for iPhone and iPad**
Clean and easy to read in dark or light mode, with side-by-side layouts on iPad and wider screens. On supported iPhones and iPads running iOS or iPadOS 26 and later, on-device Apple Intelligence answers questions about your network using read-only lookups.

## Private by design

DashyNMS talks directly to your own LibreNMS server, and to Graylog and Unimus if you set them up. There is no account to create and no tracking. Error reports and usage measurements are sent only if you turn them on, and never include your server, devices, names or tokens. Intelligence runs on the device using Apple Intelligence, so your questions and network data are not sent to DashyNMS or to a third-party AI service. Your API token is kept in your phone's keychain and goes only to your server. See [PRIVACY.md](PRIVACY.md) and the full [privacy policy](https://dashynms.pckp.net/mobile/privacy/).

## Get the app

- **iPhone and iPad:** available on the App Store; see the [DashyNMS Mobile page](https://dashynms.pckp.net/mobile/) for the store link.
- **Android:** coming later. Test builds are on [GitHub Releases](https://github.com/DashyNMS/mobile/releases).

## What you need

- A LibreNMS server you can reach from your phone, over your network or a VPN.
- An API token from it. In LibreNMS, open your user menu, then **API → API Settings → Create API access token**. If you don't have access, your LibreNMS administrator can make one for you in a couple of minutes.

Open the app, enter your server's address and paste the token. That's it.

## Help and feedback

- New here? The [user guide](docs/guide/README.md) covers signing in, alerts, devices, notifications and Intelligence.
- Stuck? The [support page](https://dashynms.pckp.net/mobile/support/) answers the common questions: can't reach the server, self-signed certificates, notifications, empty widgets.
- Found a bug or have an idea? [Open an issue](https://github.com/DashyNMS/mobile/issues).

---

<sub>DashyNMS isn't affiliated with LibreNMS. LibreNMS is a trademark of its respective owners.<br>
Project-owned code and assets are MIT licensed; see [LICENSE](LICENSE) and [notices](NOTICES.md).<br>
Found a security problem? See [SECURITY.md](SECURITY.md). Technical notes are in the [developer guide](docs/DEVELOPMENT.md).</sub>

Core is consumed as a pinned [DashyNMS.Core](https://github.com/DashyNMS/core) NuGet package. Building requires a GitHub Packages token with `read:packages`; see [Developing](docs/DEVELOPMENT.md#building). Mobile versions are independent of Core and desktop.


## Contributing and accessibility

See [CONTRIBUTING.md](CONTRIBUTING.md) for reports, proposed changes and validation,
[ACCESSIBILITY.md](ACCESSIBILITY.md) for barriers and supported environments, and
[the code of conduct](CODE_OF_CONDUCT.md) for community participation.
Report vulnerabilities privately under [SECURITY.md](SECURITY.md).
