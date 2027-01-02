# Ask about your network with Intelligence

Intelligence answers questions about your network in plain words: what is alerting, how a device is doing or what changed overnight. It uses read-only lookups, so it cannot change anything on your network.

On iPhone and iPad, Apple Intelligence works out the answers on the device. Your questions and the network data Intelligence reads are not sent to DashyNMS or to a third-party AI service. The app still contacts your own LibreNMS, Graylog and Unimus servers to look things up.

![Intelligence answering which devices are down and where they are](../images/intelligence.png)

## What you need

- iOS or iPadOS 26 or later.
- A device that supports Apple Intelligence.
- Apple Intelligence turned on in the Settings app, under **Apple Intelligence & Siri**, with its model downloaded.

Intelligence is not available on Android, or on older iPhones and iPads, in 27.1.

## Turn it on

1. Open **Settings → Intelligence**. If it cannot run on your device, the page says why.
2. Choose **Turn on Intelligence** and read the on-device notice.
3. Choose **Turn on**, then open **More → Intelligence**. You can pin it to the tab bar.

## Ask

1. Type a question, or tap one of the starter questions.
2. Watch what Intelligence looks up. You can stop the answer at any time.
3. Tap a device, alert or other item in the answer to open it.

Graphs fill the width of the answer card. Tap a graph to open a larger preview.

On narrow screens, tables with clear column headings show each row as labelled fields. If a table scrolls sideways, swipe it to see the remaining columns. **Jump to latest** appears beside the question field when you scroll back through a chat.

Be specific: name the device, site or port. The on-device model holds less context at once than desktop models, so it looks up fewer things per question. Ask about one part of the network at a time, and start a **New chat** when you change subject.

Answers can be wrong, and lookups can use data that is a few minutes old. Check LibreNMS before acting. When a source cannot be read, the answer says so.

## Ask about optics, dropped packets and PoE

- **Optics:** ask which optics are closest to their limits, or for one switch's transceivers. Answers give the light level and how far it is inside or past its limit; for one switch they also give each module's port and model. A light level with no limits of its own is judged by your dBm thresholds, and the answer says so.
- **Dropped packets:** ask whether a named port is discarding packets. The answer covers LibreNMS's last poll, in each direction, with the length of that poll.
- **PoE history:** ask for a graph of a port's PoE power. Only some switches report it for each port.

*Unknown* means LibreNMS had nothing to report, for example an optic with no reading, a counter that was reset or a port with no PoE history. It doesn't mean zero. Transceiver modules need LibreNMS 26.12 or later.

## Ask about firmware vulnerabilities

With vulnerability checks on, ask which devices a CVE affects, which vulnerabilities to review first, or which devices couldn't be assessed. Answers use the results **Vulnerabilities** already holds for the devices your account can see, with the dates they were checked. Asking never starts a check or sends anything to NVD or CISA.

A potential match means the installed version is in the published range. It doesn't mean the affected feature is in use or the device was compromised. If checks are off, Intelligence says so; see [Review firmware vulnerabilities](vulnerabilities.md) to turn them on.

## Ask about something on screen

1. Swipe a row and tap **Ask**, or press and hold it. With VoiceOver, use the **Ask Intelligence** action.
2. If a chat is already open, choose **New chat** or add it to that chat.
3. Tap a suggested question, or type your own. Nothing is sent until you do.

You can ask about devices, ports, sensors, alerts, alert rules, event and alert log lines, Graylog messages, neighbours, Network Search results and Unimus backups. On the network map, tap a device and choose **Ask**.

On a graph, choose **Explain this graph**. The question carries the graph's name and the time you are looking at. On models with less room, Intelligence reads the graph's details rather than the picture, and the answer says so.

What you are asking about appears above the question. Tap it to remove it. It goes with that one question; the device it came from stays in **Spotlight** for the rest of the chat. Very long messages are shortened to fit the on-device model.

![Intelligence with a log line above the question box and two suggested questions](../images/intelligence-ask.png)

Backups are only offered while **Configuration text** is on, and only their dates are attached.

## Keep a chat to part of the network

Use **Spotlight** to keep the chat to specific devices, a group or a location. Choose **Add to Spotlight** on an item in an answer to add it too.

## Choose how much detail you get

Choose **Brief**, **Balanced** or **Detailed** for the next answer, or set **Default detail** in **Settings → Intelligence**.

**Colour status indicators** shows states in colour inside answers. **Configuration text** controls what Unimus lookups share with the on-device model: **Summary** for backup dates and change counts, **Full redacted text** for the configuration with secrets removed, or **Off**.

## Saved chats

Chats are saved, encrypted, on this phone for the server you are signed in to. Rename, pin or delete one from **Chats**. Turn on **Single-chat mode** to use one chat without saving new conversation history; it hides existing saved chats without deleting them. Use **Delete saved chats** if you want to remove every saved chat on this phone.

**Export conversation** shares a chat as Markdown or PDF. Check the file before sending it, because it names your devices.

## Report an answer

Press and hold an answer and choose **Report this answer** (or use the **Report this answer** custom action in VoiceOver). Remove any device names and addresses from the preview, then open it in your email app. Nothing is sent until you send that email.

See [Privacy and your data](../reference/your-data.md#intelligence).
