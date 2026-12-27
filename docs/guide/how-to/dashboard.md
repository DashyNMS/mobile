# Arrange your dashboard

The dashboard holds the cards you choose. A new dashboard offers **Use the starter dashboard**, which adds a ready-made set, or **Choose cards…**.

![Dashboard showing Alerts, Devices and Needs attention cards](../images/dashboard.png)

## Add a card

1. On **Dashboard**, tap the sliders button (**Edit dashboard**). It sits at the top right, or beside the tab bar on iOS 26 and later.
2. Choose **+ Add a card**.
3. Search, or browse by category. **Suggested** picks out cards that fit what you have set up.
4. Tick one card or several, then choose the **Add** button, which names what you ticked.

Some cards need setting up. Choose **Set up** on a card to pick its sensors, its device and graph, or what it filters to.

| Card | What it shows |
| --- | --- |
| **Alerts** | Critical, warning, OK and acknowledged counts |
| **Needs attention** | The five critical or warning alerts most in need of attention, with named filter chips and a **Clear filters** action when filters hide matches |
| **Devices** | How many devices are up, down, in maintenance and disabled |
| **Pinned devices** and **Recently viewed** | Quick links back to devices |
| **Sensors** | Readings you pick, coloured by their limits |
| **At-risk optics** | Critical and warning optical power readings plus the healthy readings closest to their limits, reusing the shared sensor poll |
| **Graph** | One graph for a device or port |
| **Top interfaces**, **Top errors** and **Top devices** | The busiest or most troubled items |
| **Wireless** | Access points and clients on each controller |
| **PoE budgets** | Switch Power over Ethernet budget use (fullest first, including multi-supply switches and unknown totals), reusing the shared sensor poll |
| **Vulnerabilities** | Firmware CVE matches in one of [five views](#choose-what-a-vulnerabilities-card-shows) |
| **Event log** and **Graylog** | The newest entries; tap one to open it |

You can add several **Sensors**, **At-risk optics**, **Graph**, **Top interfaces**, **Top errors**, **Top devices**, **Vulnerabilities**, **Event log** and **Graylog** cards. Open **More** (⋯) on a card and choose **Duplicate** to copy it with its set-up.

## Choose what a Vulnerabilities card shows

Tap the button beside the card's title, such as **Severity totals ▾**, and pick a view:

| View | What it counts | What a tap opens |
| --- | --- | --- |
| **Severity totals** | CVEs of each severity | Findings of that severity |
| **Critical CVEs** | Critical CVEs, with how many devices each matches | That CVE's findings |
| **Newly detected** | CVEs this phone first matched to a device in the last seven days, whenever the CVE was published | The new matches for that CVE |
| **Affected devices** | Devices with at least one CVE, worst first | That device's vulnerabilities |
| **Firmware coverage** | Devices assessed, unsupported, missing a firmware version or uncertain | Those devices |

A CVE counts once, however many devices it matches. Lists show the first five, and **See all** opens **Vulnerabilities** with a matching filter or sort order. To watch several views at once, add the card more than once.

The card uses the results of your [firmware vulnerability checks](vulnerabilities.md) and never starts a check of its own. It covers only the devices your LibreNMS account can see, and says when results are stale or some devices couldn't be assessed. If checks are off, choose **Set up vulnerability checks**.

## Change the order

Drag a card in **Edit dashboard**, or open **More** (⋯) on it and choose **Move earlier** or **Move later**. Changes save automatically. On wider screens (including iPhone Duo's unfolded portrait display and iPad), cards fill two or three columns. When **Alerts** and **Devices** lead the dashboard, they sit aligned side by side at the top while remaining cards pack into the shortest column without stretched gaps, and wide single-column landscapes lay Alerts and Devices counts out in a compact four-across strip.

**Remove** is in the same menu. **Undo** appears for a few seconds after you remove a card.

## Filter a log card by device, group or location

1. In **Edit dashboard**, choose **Set up** on an **Event log** or **Graylog** card.
2. Choose its Spotlight: specific devices, a group or a location.
3. Choose **Save**.

The card then shows only entries from those devices. **See all** opens the full log with the card's filter.
