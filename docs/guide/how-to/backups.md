# Check and compare configuration backups

The **Backups** page shows whether every device has a recent configuration backup, what changed lately, and how one device's configuration differs from another's.

Backups come from Unimus. **Backups** appears in **More** once you've [connected it](integrations.md#connect-unimus).

## See what isn't backed up

Open **More → Backups**. Devices whose last backup failed come first, then those that are overdue or have never been backed up.

![Backups page with failed, overdue and missing backups first](../images/backups.png)

- **Failed** means the last backup didn't work. The time shown is the last one that did.
- **Overdue** means the last backup is more than 7 days old. Change the limit under **Settings → Unimus → Overdue after (days)**.
- **No backup** means the device is in Unimus but has never been backed up.
- **Not found** means no device in Unimus has this one's name or address. **Several matches** means more than one does. Both are counted under **Unmatched**.

Tap a count at the top to hide or show those devices. Use the filter to show one location or device group, and search by name, address or location.

Pull down to refresh.

## See what changed

Tap **Changed** to list the devices whose configuration changed in the last 7 days, newest first. Tap one, then **See what changed**.

Lines starting with **-** were removed and lines starting with **+** were added. Use the arrows to move between changes, and **Show context** to see the lines in between.

A device's details also have **Backup history**, with every backup to read, search or share.

## Compare devices

1. Choose the tick, or press and hold a device. The tick is beside the title or in the row of buttons near the bottom or side of the screen, depending on your device. On a small screen turned sideways, it can be under **•••** as **Select devices**.
2. Tick the devices you want, then choose **Compare**.

![Comparing three switches against core-sw-01](../images/backup-compare.png)

Each device's latest configuration is compared against one of them, named at the top with the date of its backup.

- Tap a device's name to see how it differs. The numbers are lines added and removed.
- **Change** compares against another device, or an older backup.
- **Version** shows an older backup of the device you're looking at.

To start from one device, open its details and choose **Compare with another device**.

Some backups aren't text, such as a file only the device can read. The page says so, because there are no lines to compare.

Check what you share: a configuration can hold sensitive details.

## Back up now

Open a device's details and choose **Back up now**. To back up several, tick them in the list and choose **Back up now**; you're told how many will start before anything happens.

The page then says how many backups started and how many were refused. One is usually refused because it's already running. The list refreshes after a minute to show the new backups.
