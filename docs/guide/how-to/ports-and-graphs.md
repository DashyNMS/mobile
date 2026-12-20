# Check ports and graphs

## Check a port

1. Open a device and tap **Ports**.
2. Search for the port by name or description, or open **Sort & filter** to sort or group the list.
3. Tap a port for its traffic, packet and error graphs.

A port's state, speed and traffic come from LibreNMS's last poll. A dash means LibreNMS had no reading, which is different from zero.

![Ports list for core-sw-01 showing speed, traffic and error rates](../images/device-ports.png)

## Compare over time

1. Open a device and tap **Graphs**, or open a port.
2. Choose a target under **Show** to move between the device's own graphs and one of its ports, and pick a graph under **Graph**. Your chosen time range stays selected.
3. Choose a time range (**Hour**, **Day**, **Week**, **Month**, **Year** or **Custom**). Choose **Custom** to pick exact local start and end dates and times.
4. Pinch to zoom, drag sideways to pan, or choose **Select to zoom** to drag across a stretch of the graph to zoom into it. The buttons in the **Range** controls offer the same navigation without gestures: previous and next interval, zoom in and out, back and forward history, and reset.
5. On LibreNMS 26.12 and later, turn on **Compare with previous** on a device or port traffic graph to overlay the preceding equal-length period as dashed lines. The series list identifies them as **Previous in** and **Previous out** alongside their date range, and you can hide or isolate them like any other series.

![Port traffic graph for Te1/0/1 on core-sw-01](../images/port-graph.png)

Graphs request their image at the size of the graph frame so axis labels stay readable across phones, foldables and tablets. On phones, controls sit in a docked inspector below the graph with **Range**, **Series** and **Compare** tabs; drag or tap the handle at the top of the panel to collapse it for a larger graph. On medium widths (such as an unfolded foldable in portrait), Range sits beside Compare and Series without tabs. On tablets and wide screens, all controls sit in a scrolling column beside the graph.

Graphs with several lines list their series under **Series**. Tap a series to hide or show it, choose **Only** (or press and hold it) to isolate that series, and choose **Show all** to bring the rest back. When viewing a historical window, live current readings are omitted so they are not mistaken for values from the past.

If a graph is empty, try a longer time range and check that LibreNMS collects it.

## Keep a graph or reading in view

Add a **Graph** or **Sensors** card to [your dashboard](dashboard.md#add-a-card).
