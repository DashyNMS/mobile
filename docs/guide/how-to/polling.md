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

## Find overdue and slow devices

Open **More → Device polling** for every device LibreNMS polls. Overdue devices come first, then any that have never been polled, then the slowest.

![Device polling page with overdue devices first](../images/device-polling.png)

- **Overdue** means LibreNMS should have polled the device by now.
- Each count at the top hides or shows its group. **Clear filters** brings everything back.
- Search by device or poller group.
- Tap a device to open it. On an iPad or an unfolded phone, its last poll opens beside the list, with **Open device**.

Disabled and ignored devices aren't listed. A device that takes far longer than others like it is worth a look: it may be slow to answer, or have a lot of ports.

Pull down on either page to refresh it.
