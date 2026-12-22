# Change your settings

Open **More → Settings**. Each row shows its current setting.

![Settings overview showing server, preferences and services](../images/settings.png)

## Server

- See the server address and LibreNMS version, and whether the connection uses HTTPS.
- See whether the app is on the backup address, and switch back to the main one. You set a **Backup address** when you sign in; to change it, sign out and sign in again.
- Turn on **Server stores timestamps in UTC** only if alert times are out by your time zone's offset.

To sign in to a different server, sign out first.

## Tabs and appearance

- Choose your pinned tabs in **More**. See [Find your way round](../getting-started.md#find-your-way-round).
- **Appearance** follows the phone, or stays light or dark.
- **Devices** chooses which name devices go by, how many recently viewed ones to keep, and how [Network Search](network-search.md) formats MAC addresses.

## Alert checks and notifications

- **Alert checks** sets how often DashyNMS checks while it is open, from 30 seconds to 15 minutes (1 minute by default), and the count on the app icon.
- **Notifications** chooses [which alerts notify you](notifications.md).
- **Lock screen widgets** controls [what a locked iPhone shows](widgets.md#hide-details-on-the-lock-screen).

## Health thresholds

Set the warning and critical limits for optical power (dBm), signal, temperature and fan speed. A sensor's own limits in LibreNMS take precedence for the bounds they set, unless **Always use these thresholds** is on. Choose **Save** to apply them.

## Sensor definitions

Sensor definitions give state sensors names and colours, such as **Ready** or **Fan failed**. They come from a public catalogue on GitHub, checked at most once a day, and keep working offline. You can turn them off, or choose **Use my own repository**.

## Vulnerability definitions

Vulnerability definitions match LibreNMS device types to the product names that [vulnerability checks](vulnerabilities.md#unsupported-device-types-and-custom-definitions) look up. A copy comes with the app and works offline.

- **Automatic updates** checks GitHub for a newer list at most once a day.
- You can use your own public repository, or add a local file of extra mappings.
- **Update now** checks straight away. Save any changes first.

## Help

**Help** is this guide, kept in the app so it works with no signal. The line at the bottom of the contents says which version it describes. Tap the magnifier to search it. Other pages link straight to the part that explains them, such as **Help with alerts** on **Alerts**.

## Diagnostics

- **Error reports and usage** is off unless you choose to share. See [Privacy and your data](../reference/your-data.md#error-reports-and-usage).
- **Share diagnostics** builds a log to attach to a bug report. Turn on **Hide names** first to replace server names, device names and IP addresses with placeholders. It never includes your token or passwords.

## Sign out

Choose **Sign out**, then one of:

- **Sign out** stops notifications and removes your sign-in, pins, recently viewed devices and saved chats. Your settings, dashboard and server address stay.
- **Sign out and forget everything** also removes your settings, dashboard, servers, and Graylog and Unimus connections. Only the diagnostics log is kept, for bug reports.
