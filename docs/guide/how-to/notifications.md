# Choose which alerts notify you

DashyNMS polls your server for new alerts rather than receiving pushes from the server, so a notification can arrive some time after an alert fires.

| | While the app is open | In the background |
| --- | --- | --- |
| iPhone and iPad | At your chosen interval | When iOS allows, which can be hours apart. Opening the app often helps. |
| Android | At your chosen interval | About every 15 minutes, or later with battery saver on |

If you need to know the moment something breaks, also set up a LibreNMS alert transport on your server.

## Turn notifications on

DashyNMS asks for permission after your first sign-in. Choose **Allow**. If you said no, allow notifications for DashyNMS in your phone's Settings app.

Then open **Settings → Notifications**:

- **Alert notifications** turns all alert notifications on or off. They start on.
- **Critical alerts**, **Warnings** and **When an alert recovers** start on.
- **When someone acknowledges an alert** starts off.

Alerts that were already open when you signed in do not notify you. Your own acknowledgements do not notify you either.

## Choose the rules

Under **Which alerts notify you**, choose:

- **Every alert**;
- **Every alert except…**, to leave rules out;
- **Only these rules**, to pick the rules that matter.

Choose **+ Add a rule** to build the list. You can also tap **Notifications on this device** on an alert's own page to adjust notifications for that rule or device. Each list is kept when you switch between modes.

## Set quiet hours

1. Turn on **Quiet hours** and choose when they start and end. They run from 22:00 to 07:00 by default.
2. Leave **Still notify critical alerts** on if critical alerts should still come through.

## What a notification shows

Faults from one rule on one device share one notification, which updates as more appear and clears once the alert recovers. Many changes at once become one summary. Tap a notification to open its alert or group.

On Android, **Hide details on the lock screen** shows how serious an alert is without naming the device. On iPhone, set **Show Previews** to **When Unlocked** or **Never** in the Settings app under DashyNMS notifications.

Sounds are set in your phone's notification settings for DashyNMS.

## Count alerts on the app icon

On iPhone and iPad, **Settings → Alert checks → Alert count on the app icon** shows how many alerts are open. Choose which severities count, and whether acknowledged alerts count.
