# Privacy

DashyNMS Mobile talks to the LibreNMS server you sign in to, and to Graylog and Unimus if you set them up. There is no DashyNMS account, no advertising and no tracking, and nothing about your network is sent to DashyNMS.

Data leaves your phone only in the ways described here:

- **Error reports and usage, only if you choose.** After you sign in, the app asks once whether to share error reports, and separately whether to share usage and performance data. Both start off. If you turn one on, DashyNMS collects it through [Sentry](https://sentry.io):
  - Error reports include the app version, the phone's operating system and version, the processor type, and where in the app's own code an error happened.
  - Usage and performance data includes how often the app starts, which features are used, how long start-up, pages and requests take, how responsive the app is, how much memory it uses, and (if you share both) how each session ended under a random ID that is new each time.
  - Reports never include your server's address, device or other names, IP addresses on your network, tokens or passwords, readings, logs, or anything you type. There is no user or install ID.
  - Sentry sees your phone's IP address when a report is sent, as any website would, so reports are not anonymous. Sentry keeps them for at most 90 days.
  - Turn either off in Settings → Error reports and usage, and anything not yet sent is deleted.
- **Intelligence (iPhone and iPad).** On supported devices running iOS or iPadOS 26 and later, Intelligence runs on the device using Apple Intelligence. Your questions and the network data Intelligence reads are processed on the device. Nothing is sent to DashyNMS or to a third-party AI service. The app contacts your own LibreNMS, Graylog and Unimus servers to read network data. Saved chats are stored encrypted on the device. Using **Report this answer** opens an editable draft email containing your chosen reason, question and answer so you can remove any names or addresses before deciding whether to send it; nothing is sent automatically.
- **Sensor definitions.** If you use them, the app downloads sensor definitions from GitHub (the official repository, or one you choose) at most once a day. Nothing about you or your network is sent, though GitHub sees your phone's IP address as any website would.
- **Firmware vulnerability checks, only if you turn them on.** Your phone sends the vendor, product and firmware versions it matched for your devices directly to the National Vulnerability Database (NVD), run by NIST in the US. It also downloads the public list of known exploited vulnerabilities from CISA, another US government agency. Device names, IP addresses on your network, locations and API tokens are never sent. Both services see your phone's IP address. The choice applies to one LibreNMS connection. Results stay on your phone, and turning checks off deletes them.
- **Vulnerability definitions.** The app downloads the list that matches LibreNMS device types to products from GitHub (the official repository, or one you choose) at most once a day, or when you choose **Update now**. This happens even if vulnerability checks are off. Turn it off under Settings → Vulnerability definitions → **Automatic updates**. Nothing about you or your network is sent, though GitHub sees your phone's IP address as any website would.
- **Help pages.** The user guide comes bundled with the app. Opening Help also checks GitHub (`raw.githubusercontent.com`) for public guide pages for the same version, keeps a local copy, and does not check again for 30 days once it has one. It asks for files by name with a general client name. Nothing about you or your network is sent, though GitHub sees your phone's IP address as any website would. Searching help stays on your phone.
- **Map backgrounds.** Map tiles come from OpenStreetMap's tile servers, which see which map areas are loaded, as for any map website.

The full privacy policy is on the website: **<https://dashynms.net/mobile/privacy/>**. It is also linked in the app under Settings → Privacy policy.

The website is the official copy; this file is a summary of it.
