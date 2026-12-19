# Check ports and graphs

## Check a port

1. Open a device and tap **Ports**.
2. Search for the port by name or description, or open **Sort & filter** to sort or group the list.
3. Tap a port for its traffic, packet and error graphs.

A port's state, speed and traffic come from LibreNMS's last poll. A dash means LibreNMS had no reading, which is different from zero.

![Ports list for core-sw-01 showing speed, traffic and error rates](../images/device-ports.png)

## Compare over time

1. Open a device and tap **Graphs**, or open a port.
2. Choose a graph under **Graph** and a time range (**Hour**, **Day**, **Week**, **Month**, **Year** or **Custom**).
3. Use **Show** to move between the device's own graphs and one of its ports. Your chosen time range stays selected.
4. Choose **Custom** to pick exact local start and end dates and times.
5. Pinch to zoom, drag sideways to pan, or switch to **Zoom box** to drag across a stretch of the graph to zoom into it. The buttons above the graph offer the same navigation without gestures: previous and next interval, zoom in and out, back and forward history, reset and full screen.
6. On LibreNMS 26.12 and later, choose **Compare previous** on a device or port traffic graph to overlay the preceding equal-length period as dashed lines. The series list identifies them as **Previous in** and **Previous out** alongside their date range, and you can hide or isolate them like any other series.

![Port traffic graph for Te1/0/1 on core-sw-01](../images/port-graph.png)

Graphs with several lines list their series below. Tap a series to hide or show it, choose **Only** (or press and hold it) to isolate that series, and choose **Show all** to bring the rest back. On a wider screen the list sits beside the graph. When viewing a historical window, live current readings are omitted so they are not mistaken for values from the past.

If a graph is empty, try a longer time range and check that LibreNMS collects it.

## Keep a graph or reading in view

Add a **Graph** or **Sensors** card to [your dashboard](dashboard.md#add-a-card).
