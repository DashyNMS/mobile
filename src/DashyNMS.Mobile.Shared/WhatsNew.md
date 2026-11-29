# 2.0.0

## New
- **Intelligence.** Ask about your network in plain words, answered on your device by Apple Intelligence where available. It only reads. {intelligence}
- **Chat Spotlight.** Focus Intelligence on chosen devices or objects, or start a new chat from a device, alert, sensor or port. {intelligence}
- **Conversation export.** Share a chat as Markdown or PDF, with graph images and clear notes on unfinished answers. {intelligence}
- **Offline.** With no signal or the VPN down, the app opens to what it last saw, marked "Offline: last updated 07:42", and catches up as soon as the server answers. {dashboard}
- **Sign in from desktop.** Scan the QR code DashyNMS shows on your computer with the camera. The app asks first, then signs in as that computer does. {settings}
- **Alert groups.** On LibreNMS 26.10, faults are grouped by device and rule, with each fault's details and history. {alerts}
- **Event log and Graylog cards.** See the newest entries on your dashboard, filter a card with Spotlight to chosen devices, groups or locations, and tap any entry to open it. {dashboard}
- **State sensor names.** Fans and power supplies read "Ready" or "Fan failed", from the sensor definitions catalogue. {health}
- **Auto-refresh.** Logs and Graylog can refresh themselves while open. {logs}
- **Config backups.** With Unimus set up in Settings, each device lists its backups. Read or search one, compare any two, and share either. {devices}
- **Help.** The user guide is in Settings, with search, and works with no signal. Alerts, Intelligence, sign-in and Settings link straight to the page that explains them. {settings}
- **Network Search.** Find where an IP address, subnet, MAC address or name is connected, from More or the Dashboard's compass: the switch port it plugs into, the routers that know it, conflicts, and which sources couldn't be checked. Share results as CSV. {networksearch}
- **Demo.** Try the app on an example network with no server: Try the demo on the sign-in page. It keeps nothing, sends no notifications, and leaves your sign-in as it was. Intelligence has an example conversation there too, with suggested questions that answer on any phone. {dashboard}

## Improved
- **Large servers.** Alerts, Devices and Health open much sooner on servers with thousands of devices. {devices}
- **Edit dashboard.** Tick several cards to add them together, duplicate a card with its set-up, pick from suggested cards, and reorder with Move earlier or Move later. {dashboard}
- **Health.** Warning and critical readings show the limit that triggered their status, and slow sensor lists keep your last readings on screen while LibreNMS answers. {health}
- **Logs.** Entries sit under a heading for each day, with the time at the right. {logs}
- **Notifications.** One notification per alert group, and a tap opens the alert or group it was for. {alerts}
- **Graylog.** Messages from a short host name link straight to their device. {graylog}
- **iPhone layout.** Lists, device details and settings scroll behind the Liquid Glass tab bar across portrait, landscape and foldable displays, with clearer contrast, VoiceOver labels, and Ask Intelligence from any row via swipe or touch-and-hold. {dashboard}

## Fixed
- **MAC addresses on LibreNMS 26.11.** A device's MAC table shows each address's VLAN number again, for newer and older servers. {devices}
- **Alert rules on LibreNMS 26.11.** Rules that test a field removed in 26.11 show a warning explaining what to use instead. {alerts}
- **Sensors with no limits.** Custom sensors without limits show their reading without a green OK colour on the dashboard, in the sensor picker and on widgets, and are counted separately in Health summaries. {health}
- **Missing readings.** A sensor with no reading shows a dash and no colour. {health}
- **Devices with no ports.** Neighbours now lists the devices that see them, rather than showing an error. {neighbours}
- **Map theme.** The map now opens in your active light or dark theme. {map}
- **Device states in widgets and the network map.** Pinned-device widgets and the network map now use the same state names as the device list, including Maintenance and Unknown. {networkmap}
