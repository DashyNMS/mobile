# Use maps, neighbours and health readings

## See your sites on a map

Open **More → Map**. Each LibreNMS location with coordinates has a pin with its device count, shown in red if any device there is down. Tap a pin, then **Show in Devices**. Devices without coordinates are counted rather than dropped. To set a location's coordinates, see [Locations](devices.md#see-and-change-locations).

![Map with device counts at four sites, two of them with devices down](../images/map.png)

The map's background comes from OpenStreetMap, so it needs an internet connection.

## See what's connected

Open **More → Network map** for a diagram of devices and the links between them.

![Network map with green dots for devices that are up, red for down, and lines for their links](../images/network-map.png)


- Pinch to zoom, and drag to move round.
- Use **Find a device** to jump to one. Tap it for its details, **Open** or **Neighbours**.
- Drag a device to move it. **Reset layout** puts everything back.
- **Unlinked** lists devices with no known links.

## Check links between devices

Open **More → Neighbours** for every link LibreNMS discovered with CDP or LLDP. Links that are down, or whose device is down, come first. Search by name, port or platform, and tap a link to open either end.

**Neighbourhoods** group neighbours by the name, description, port or protocol they announce, or the switch port they use. Use **Add** to make one.

## Check sensor readings

Open **Health** and choose **dBm**, **Signal**, **Temperature** or **Fan speed**. Readings from across the network appear problems first. Under **dBm**, optical power readings are ordered by severity and then by proximity to their nearest limit, showing the margin to or past the limit alongside a headroom bar; a note explains when readings have no LibreNMS limits of their own and use your app thresholds. Filter by **Critical**, **Warning** and **OK**, or search. Tap a transceiver optical reading to open its device's **Transceivers** page on that module (falling back to **Sensors** on older servers or restricted accounts), or tap any other sensor to open its device's **Sensors** page.

![Health screen showing optical power readings and how far each one is from its limit](../images/health.png)

On iOS, Health aligns readings, statuses and limits in columns when they fit at your text size. A warning or critical row names the upper or lower limit that triggered it. Limits follow **Settings → Health thresholds** and the sensor's limits in LibreNMS. A sensor with no reading shows a dash.

State sensors, such as fans and power supplies, appear on each device's **Sensors** page. They show a name such as **Ready** or **Fan failed** when [sensor definitions](settings.md#sensor-definitions) know the state.

## Check wireless

Open **More → Wireless** for every wireless controller and access point with its clients. Anything down or outside its limits comes first. Tap one for its readings and to open the device.

![Wireless page listing a controller and two access points with their clients](../images/wireless.png)

## Check routing

**More → Routing** has a page for each kind of routing LibreNMS finds on your network, so you may see one, two or all three. If you see none, LibreNMS hasn't found any, or the app couldn't check: pull down on another page to test your connection, then open **More** again. One your account isn't allowed to read is listed too, and its page says so.

- **BGP** lists every session, problems first. **Reset recently** means the session came back up within the last hour. A session that was shut down on purpose is grey and comes last.
- **OSPF** lists OSPF and OSPFv3 neighbours, with those that aren't full first. **Two way** counts as healthy, as it's normal between two routers that are neither the designated router nor its backup.
- **VRFs** lists each VRF with its route distinguisher and interfaces.

Tap a line for the rest of its details and to open the device. These pages only read from LibreNMS.

![BGP page with a session that is down, then one that reset recently](../images/bgp.png)
