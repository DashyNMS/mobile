# Schedule maintenance and rediscover devices

## Schedule maintenance

1. Open a device and choose **Maintenance** (labelled **Maintain** in the compact phone strip). For several devices, press and hold one in **Devices**, tick the others, then choose **Maintenance** in the bar.
2. Leave **Start now** on, or turn it off and choose a date and time. Times use the LibreNMS server's own clock.
3. Choose how long maintenance lasts.
4. Under **Alerts during maintenance**, choose **Skip alerts**, **Mute alerts** or **Run alerts as normal**.
5. Add a title and notes if you like, then choose **Schedule**. On iOS, the form scrolls above the button.

![Schedule maintenance form with start time, duration and alert options](../images/maintenance.png)

Going back discards the form without scheduling anything. If LibreNMS refuses one device, DashyNMS names it and still schedules the others; if LibreNMS refuses your account as a whole, scheduling stops there and leaves any earlier devices scheduled. Scheduling requires permission on your LibreNMS account.

To put every device in a poller group into maintenance when its pollers have stopped, see [Quiet a group whose pollers are off](polling.md#quiet-a-group-whose-pollers-are-off).

## Rediscover a device

After changing a device's hardware or ports, open it and choose **Rediscover**. A card under the device's header says when you asked, and stays there on the device's section pages too. LibreNMS runs discovery when it is next able to, so this can take several minutes.

When LibreNMS reports a newer discovery, the card says it has finished. Choose **Refresh details** to load what changed, or **×** to put the card away. **Vulnerabilities** has no **Refresh details**: it uses new firmware once the app next updates its device list. LibreNMS doesn't discover a disabled device, and the card says so. Closing the card stops DashyNMS checking, but LibreNMS still runs the discovery.

For several devices, press and hold one in **Devices**, tick the others and choose **Rediscover**. This shows how many were requested rather than a card for each.
