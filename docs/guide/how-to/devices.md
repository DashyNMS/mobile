# Find and investigate a device

## Find a device

1. Open **Devices**.
2. Search by name, address, operating system, hardware, location, type, contact, serial number or device ID.
3. Tap **Up**, **Down**, **Maintenance** or **Disabled** to narrow the list (or open **Status** at larger text sizes or on short screens), or open **Sort & filter** for type, location, group and sort order.

Devices you opened recently sit in a strip above the list.

To see devices by group or site instead, use [Groups and Locations](#see-and-change-groups).

![Devices list with status filters, recently viewed strip and pinned devices](../images/devices.png)

## Pin a device

Tap the pin at the right of a device's row, or pin it from its own page. Pinned devices stay at the top of Devices and on the dashboard's **Pinned devices** card.

## Work on several devices

Press and hold a device, then tick the others. Use **Pin**, **Unpin**, **Rediscover** or **Maintenance** in the bar.

## Look into a device

Tap a device to open it. Its page starts with:

- its name, state, hardware, operating system and IP address;
- **Rediscover**, **Maintenance** (labelled **Maintain** in the compact phone strip), **SSH** and **Telnet** (SSH and Telnet open in whichever app on your phone handles those links);
- 30-day availability, uptime, ports up and active alerts;
- the **Device** card with key facts first (choose **Show more details** to expand serial number, object ID, polling times and description).

![Device detail page for core-sw-01 showing actions and status tiles](../images/device-detail.png)

The cards below cover ping response, alerts, [dependencies](#see-and-change-what-a-device-depends-on), availability, resources (CPU, memory, storage and switch PoE budgets when reported by sensors), sensors, connections and the busiest ports. Tap a card for its full page. Depending on the device, there are also pages for:

- [ports and graphs](ports-and-graphs.md);
- transceivers (on LibreNMS 26.12 and later), with pluggable module details, link state, lane-by-lane DDM optical readings, graph links and CSV export;
- neighbours, as a list and a diagram;
- VLANs, MAC addresses (FDB) and ARP;
- routing (BGP, OSPF and VRFs), wireless and inventory;
- the event log, [Graylog](integrations.md) and [config backups](integrations.md#read-and-compare-config-backups).

Pages a device has no data for are hidden. If your account does not have permission to read one, its card says so rather than showing it as empty.

## See and change what a device depends on

A device's **Dependencies** card shows the devices it depends on (its parents) above it and the devices that depend on it below. Tap one to open its page. When a device is down, the card says how many devices sit behind it, including those behind other devices. With more than six devices below, the card shows six, starting with any that are down, and **Show all** opens the full list in Devices.

![Dependencies card for bristol-rtr-01, which is down with one device behind it](../images/device-dependencies.png)

To change the parents:

1. Tap **Edit** on the card.
2. Tick each device this one depends on, and untick any it doesn't. Search by name, address or location to find one.
3. Tap **Save**. Nothing changes until you do, and going back discards your changes.

LibreNMS holds back a device's alerts while all of its parents are down, so an outage alerts you about the device that failed rather than everything behind it.

A device that already depends on this one can't be ticked, because that would make a loop. If your account isn't allowed to edit devices, **Edit** is turned off once LibreNMS has refused a change, and the card says why.

The dependency map and suggested parents are in DashyNMS on a computer.

## See and change groups

**More → Groups** lists each device group with how many devices it has and how many are down, those with devices down first. Tap a group to see its devices. From there, **See in Devices** opens the Devices list with only that group.

![Groups list showing four entries, one with three devices down](../images/groups.png)

Groups belong to LibreNMS, so a change here affects everyone who uses your server.

1. In **More → Groups**, tap **New group** (+), or open a group and tap **Edit** (the pencil).
2. Give it a name. The description is optional.
3. For a new group, choose how it gets its devices. This can't be changed later.
   - **You choose:** tap the row under **Devices** and tick them.
   - **Chosen by rule:** tap **Add condition** and choose a field, a test and a value. LibreNMS adds every device that matches, and keeps the group up to date. **Add group** is for conditions that belong together.
4. Tap **Save**. Going back without saving discards your changes.

![Editing a group that LibreNMS fills with wireless devices](../images/group-editor.png)

**Delete group** is at the bottom of the group's page and asks first. Its devices stay in LibreNMS.

If somebody else changed the group after you opened it, DashyNMS asks before replacing their changes. If your account isn't allowed to change groups, the buttons are turned off once LibreNMS has refused a change, and the page says why.

## See and change locations

**More → Locations** works the same way for your sites. A location's page shows its coordinates and devices, with **See in Devices** and **See on Map**.

To add one, tap **New location** (+) and enter a name, a latitude and a longitude. To change one, open it and tap **Edit**. You don't choose its devices: LibreNMS puts a device at the location whose name the device reports.

If a location's devices report coordinates of their own, LibreNMS may move it again after you change it. The form says when that can happen.

**Delete location** asks first and says how many devices will be left without a location. The devices themselves stay in LibreNMS.

## Add a device

1. In **Devices**, tap **Add device** (+). On a small or short screen it may be in the **…** menu.
2. Enter the device's hostname or IP address.
3. Choose how LibreNMS checks it:
   - **SNMP:** choose the version and enter the community, or the v3 username and passwords. Leave the community or username blank to try the ones your server is set up with.
   - **Ping only:** for a device without SNMP. You can enter its operating system, system name and hardware, as LibreNMS can't read them.
4. Under **Options**, choose the poller group, the location, how LibreNMS matches ports and the SNMP port and transport, if you need to.
5. Tap **Add device**.

![Adding switch-09.example.net by SNMP v2c](../images/add-device.png)

LibreNMS tries to reach the device first, so this can take a while. If it can't, the form says why and keeps what you entered. Turn on **Add without checking** to add it anyway; for SNMP, enter the community or the v3 username and passwords first, as LibreNMS won't try its own.

DashyNMS sends the community and passwords to your LibreNMS server and doesn't keep them.

To add several devices at once, use [DashyNMS on a computer](https://github.com/DashyNMS/desktop/wiki).

## Edit, rename or delete a device

1. Open the device and tap **Edit** on its **Device** card.
2. Change what you need. Tap a row such as **Location** or **Poller group** to change it on its own page. To rename the device in LibreNMS, change **Hostname or IP address**.
3. Tap **Save**. Going back without saving discards your changes.

![Editing core-sw-01, with its hostname, type, location and contact](../images/edit-device.png)

**SNMP settings** shows **Not changed** because LibreNMS doesn't share the ones it has. The version and credentials you enter there replace them when you save. Leave the port blank, or the transport on **Default**, to keep the one LibreNMS has.

**Disabled** stops polling and alerts. **Ignore alerts** keeps polling the device without alerting, and **Ignore status** leaves it out of availability.

**Delete device** is at the bottom of the page and asks first. Its history and graphs are deleted too, and this can't be undone.

If your account isn't allowed to add, edit or delete devices, the button is turned off once LibreNMS has refused a change, and the page says why.

The example network accepts these changes but doesn't keep them.

## Search within a page

Use the magnifier on a device's section, for example to find one port or sensor. On iOS 26 and later the buttons sit in a row at the bottom or side of the screen. On earlier iOS versions and on Android they sit at the top. The search stays active after you close the keyboard, and a summary line shows what is filtered.

Inventory opens folded. Use **Expand all** and **Collapse all**, or **Show ports** to include them.

## Change which name is shown

**Settings → Devices → Device names** chooses the hostname, the system name or another name LibreNMS holds.
