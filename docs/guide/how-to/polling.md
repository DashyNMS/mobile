# Check that polling is keeping up

When LibreNMS stops polling a device, its graphs stop and its status goes out of date without an alert. The **Server** pages in **More** show whether LibreNMS's pollers are running, and which devices they're missing.

You need LibreNMS 26.4 or later. The two pages use separate permissions in LibreNMS, so you may be able to see one and not the other.

## See whether your pollers are reporting

Open **More → Pollers**. Pollers that have gone silent come first, then those with little room left. Each shows its poller groups, when LibreNMS last heard from it and its load.

![Pollers page with one poller not reporting and one near its limit](../images/pollers.png)

- **Not reporting** means nothing has been heard from the poller for a fifth longer than its polling interval, so six minutes for the usual five. Check that its server is on and that the LibreNMS service is running there.
- **Load** is how much of its workers' time polling used. From 90% a poller is **Near its limit**. From 100% it's **Over its limit**, and devices may be polled late.
- **Pending**, in a poller's details, is how many devices were still waiting when it last reported.

Tap a poller for its details. If devices in its groups are overdue, **Show its overdue devices** lists them. If your account isn't allowed to see them, the button is off and says why.

If LibreNMS polls from cron rather than with its dispatcher service, it doesn't report groups, pending devices or load. You see how long the last run took instead.

## See pollers by poller group

Tap the filter button, by the tab bar on iPhone and iPad and at the top on Android, and set **Group** to **By poller group**. Each poller group gets a card with how many of its pollers are reporting and how many of its devices are overdue. DashyNMS remembers the choice.

![Pollers grouped by poller group, with every poller in Bristol off](../images/poller-groups.png)

Groups with problems come first and start open. Tap a card's heading to open or close it. A poller that serves several groups is in each of their cards, and a poller that doesn't say which groups it serves is under **Poller group not reported**.

**All pollers off** means nothing is polling that group's devices, so LibreNMS can't tell whether they're up.

## Quiet a group whose pollers are off

When every poller in a group has stopped reporting, its card offers **Put into maintenance…**. DashyNMS never does this by itself.

1. Group the page **By poller group**, then tap **Put into maintenance…** on the group's card.
2. Check how many devices and unacknowledged alerts it covers, and choose how long maintenance lasts. It always starts now.
3. Leave **Acknowledge existing alerts** on to acknowledge the group's open alerts, and new ones until the window ends. Turn it off to leave alerts alone.
4. Tap **Schedule**.

![Maintenance form for the Bristol poller group](../images/poller-group-maintenance.png)

The card then shows when maintenance ends, how many devices are in it and how many alerts are acknowledged. If LibreNMS refused some devices, it names them and offers **Try again**.

- **New alerts may wait.** Phones pause apps in the background, so new alerts may only be acknowledged when you next open DashyNMS.
- **Maintenance can't be ended early here.** Only LibreNMS can do that. The devices stay in maintenance until the window ends, even if the pollers come back sooner.
- **Stop acknowledging** leaves new alerts active from then on. Alerts already acknowledged stay that way until the window ends.
- **When the window ends,** alerts DashyNMS acknowledged that are still open return to active, the next time the app runs. Open it within a day of the window ending, or they stay acknowledged. Alerts that someone has changed since are left alone.

You need permission in LibreNMS to edit devices, and to acknowledge alerts if you leave that on.

## Find overdue and slow devices

Open **More → Device polling** for every device LibreNMS polls. Overdue devices come first, then any that have never been polled, then the slowest.

![Device polling page with overdue devices first](../images/device-polling.png)

- **Overdue** means LibreNMS should have polled the device by now.
- Each count at the top hides or shows its group. **Clear filters** brings everything back.
- Search by device or poller group.
- Tap a device to open it. On an iPad or an unfolded phone, its last poll opens beside the list, with **Open device**.

Disabled and ignored devices aren't listed. A device that takes far longer than others like it is worth a look: it may be slow to answer, or have a lot of ports.

Pull down on either page to refresh it.
