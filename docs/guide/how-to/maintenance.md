# Schedule maintenance and rediscover devices

## Schedule maintenance

1. Open a device and choose **Maintenance** (labelled **Maintain** in the compact phone strip). For several devices, press and hold one in **Devices**, tick the others, then choose **Maintenance** in the bar.
2. Leave **Start now** on, or turn it off and choose a date and time. Times use the LibreNMS server's own clock.
3. Choose how long maintenance lasts.
4. Under **Alerts during maintenance**, choose **Skip alerts**, **Mute alerts** or **Run alerts as normal**.
5. Add a title and notes if you like, then choose **Schedule**. On iOS, the form scrolls above the button.

![Schedule maintenance form with start time, duration and alert options](../images/maintenance.png)

Going back discards the form without scheduling anything. If LibreNMS refuses one device, DashyNMS names it and still schedules the others; if LibreNMS refuses your account as a whole, scheduling stops there and leaves any earlier devices scheduled. Scheduling requires permission on your LibreNMS account.

## Rediscover a device

After changing a device's hardware or ports, open it and choose **Rediscover**. For several devices, press and hold one in the list, tick the others and choose **Rediscover**. LibreNMS runs discovery when it is next able to, so the change may take several minutes to appear.
