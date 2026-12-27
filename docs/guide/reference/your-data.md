# Privacy and your data

DashyNMS Mobile talks to your LibreNMS server, and to Graylog and Unimus if you set them up. There is no DashyNMS account, no advertising and no tracking. This page is a summary; the [privacy policy](https://dashynms.net/mobile/privacy/) is the full version.

## What's kept on your phone

- Your LibreNMS and Unimus API tokens, and your Graylog password or token, kept in the phone's keychain or keystore. Turn off **Remember token on this device** when signing in if you don't want the LibreNMS API token saved.
- Your settings, dashboard layout and pinned items.
- What the app last saw, for offline viewing and widgets. Widgets never hold your API token.
- Saved Intelligence chats, stored encrypted on the device.
- Sensor definitions, if you use them, and vulnerability definitions.
- Firmware vulnerability results, if you turn checks on. Turning them off deletes the results for that connection.
- A local diagnostics log of recent app activity, which stays on your phone unless you share it.

## What leaves your phone

- Requests to your own LibreNMS, Graylog and Unimus servers.
- Map areas you view, sent to OpenStreetMap's tile servers.
- Requests to GitHub for sensor definitions, at most once a day. Nothing about you or your network is included, though GitHub sees your phone's IP address as any website would.
- Requests to GitHub for vulnerability definitions, at most once a day, even if vulnerability checks are off. They include nothing about you or your network, though GitHub sees your phone's IP address. To stop them, turn off **Automatic updates** in **Settings → Vulnerability definitions**.
- If you turn on [firmware vulnerability checks](../how-to/vulnerabilities.md), the vendor, product and firmware versions of your devices, sent directly to NIST's National Vulnerability Database (NVD). The app also downloads CISA's public list of known exploited vulnerabilities. Device names, network addresses, locations and API tokens are never sent, though both services see your phone's IP address.
- Requests to GitHub (`raw.githubusercontent.com`) for this guide's public pages when you open **Help**. The app asks for files by name, with nothing about you or your network, though GitHub sees your phone's IP address. Once the app has a copy, it does not check again for 30 days. Searching help stays on your phone.
- Error reports and usage data, only if you turn them on.

## Error reports and usage

After you sign in, DashyNMS asks once whether to share error reports, and separately whether to share usage and performance data. Both start off. Change them later in **Settings → Error reports and usage**.

What you share goes to DashyNMS through Sentry. Reports never include your server address, device names, network IP addresses, tokens, passwords, readings, logs or anything you type. Sentry sees your phone's IP address when a report is sent, so reports are not anonymous, and keeps them for at most 90 days. Turn either off and anything not yet sent is deleted.

## Intelligence

On supported iPhones and iPads running iOS or iPadOS 26 and later, Apple Intelligence works out answers on the device. Your questions and the network data Intelligence reads stay on the device; nothing is sent to DashyNMS or to a third-party AI service. The app contacts your own LibreNMS, Graylog and Unimus servers to read network data. Questions about firmware vulnerabilities use the results saved on your phone, so they send nothing to NVD or CISA. Using **Report this answer** opens an editable draft email containing your chosen reason, question and answer so you can remove any names or addresses before deciding whether to send it; nothing is sent automatically.

## Remove your data

**Sign out and forget everything** in **Settings** removes what DashyNMS saved on this phone, except its diagnostics log, and tells you if any saved chats could not be removed. Deleting the app removes everything left. To cancel the API token, revoke it in LibreNMS. If you signed in with a computer's QR code, that computer uses the same token.
