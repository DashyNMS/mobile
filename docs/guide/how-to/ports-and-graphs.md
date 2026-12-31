# Check ports and graphs

## Check a port

1. Open a device and tap **Ports**.
2. Search for the port by name or description, or open **Sort & filter** to sort or group the list.
3. Tap a port for its traffic, packet, error and PoE draw graphs.

A port's state, speed and traffic come from LibreNMS's last poll. A dash means LibreNMS had no reading, which is different from zero. Opening a port fetches its last-poll discard statistics on demand so the port list stays fast. On the **Errors** graph, inbound and outbound discard totals, changes since the previous poll and rates sit inside **Series** (with a quiet cue under the time window when discards rose, and **Reset** when a counter went backwards). **PoE draw** plots per-port wattage history (**Consumption**, **Peak**, **Allocated** and **Available**) when LibreNMS collects it; ports without per-port PoE history show a calm empty state with a link to the switch's PoE budget under **Resources**, leaving the **Errors** graph unaffected.

![Ports list for core-sw-01 showing speed, traffic and error rates](../images/device-ports.png)

## Check every port

Open **More → Ports** for every port on the network, problems first: ports with errors, then ports that are down, then the busiest. A port is **Busy** from 50% of its speed.

- Each count at the top hides or shows its group. **Admin-down** is ports switched off on purpose, which come last.
- Search by port, description or device.
- Tap a port for its graphs, or for its details if LibreNMS has no interface name for it. On an iPad or an unfolded phone, its details open beside the list, with **Open device**, and **Open graphs** if it has an interface name.

A port whose device is down says **Device down**, because its last reading is out of date. Ports that are admin-down or not monitored keep saying so.

![Ports page with one port in error, then ports that are down](../images/ports.png)

## Compare over time

1. Open a device and tap **Graphs**, or open a port.
2. Choose a target under **Show** to move between the device's own graphs and one of its ports, and pick a graph under **Graph**. Your chosen time range stays selected.
3. Choose a time range (**Hour**, **Day**, **Week**, **Month**, **Year** or **Custom**). Choose **Custom** to pick exact local start and end dates and times.
4. Pinch to zoom, drag sideways to pan, or choose **Select to zoom** to drag across a stretch of the graph to zoom into it. The buttons in the **Range** controls offer the same navigation without gestures: previous and next interval, zoom in and out, back and forward history, and reset.
5. On LibreNMS 26.12 and later, turn on **Compare with previous** on a device or port traffic graph to overlay the preceding equal-length period as dashed lines. The series list identifies them as **Previous in** and **Previous out** alongside their date range, and you can hide or isolate them like any other series.

![Port traffic graph for Te1/1/1 on core-sw-01, with event markers below it](../images/port-graph.png)

Graphs request their image at the size of the graph frame so axis labels stay readable across phones, foldables and tablets. On phones, controls sit in a docked inspector below the graph with **Range**, **Events**, **Series** and **Compare** tabs; drag or tap the handle at the top of the panel to collapse it for a larger graph. On medium widths (such as an unfolded foldable in portrait), Range and Events sit beside Compare and Series without tabs. On tablets and wide screens, all controls sit in a scrolling column beside the graph.

## Inspect events beside a graph

1. Open any device or port graph. LibreNMS event log, alert log and outage markers load automatically for the active time window and appear in a marker rail beneath the time axis.
2. Crowded markers merge into a numbered badge. Tap a marker or badge on the rail to highlight its timestamp on the graph, inspect its details and step through grouped events.
3. Open **Events** in the inspector to toggle **LibreNMS**, **Graylog** or **Unimus** independently (when configured in Settings) and filter by category (**Alerts**, **Availability**, **Reboots**, **Interfaces**, **Sensors**, **Config** and **Logs**).
4. Tap **Open in Logs**, **Open in Graylog** or **Open backups** on an event to jump straight to the related log or backup list for that device.

When a graph does not expose a recognisable time axis, DashyNMS hides the rail and shows the same events in a time-ordered list instead. If a source reaches its read limit, is denied permission or fails to respond, DashyNMS labels the partial coverage while keeping events from healthy sources visible. Switching to another device clears all markers.

Graphs with several lines list their series under **Series**. Tap a series to hide or show it, choose **Only** (or press and hold it) to isolate that series, and choose **Show all** to bring the rest back. When viewing a historical window, live current readings are omitted so they are not mistaken for values from the past.

On iPhones and iPads with [Intelligence](intelligence.md#ask-about-something-on-screen) turned on, choose **Explain this graph** to ask about the graph and time on screen.

If a graph is empty, try a longer time range and check that LibreNMS collects it.

## Keep a graph or reading in view

Add a **Graph** or **Sensors** card to [your dashboard](dashboard.md#add-a-card).
