# Investigate and acknowledge alerts

Alerts lists every open alert, most severe first. Acknowledging an alert tells your team you are handling it. It does not fix the device or change the rule.

![Alerts list with severity filters and active alerts](../images/alerts.png)

## Find an alert

1. Open **Alerts**.
2. Tap **Critical**, **Warning**, **OK** or **Acknowledged** to hide or show those alerts (or open **Status** at larger text sizes or on short screens). Each filter shows its count, and your choice is remembered. **Clear** shows them all again.
3. Search by device, rule, note or alert ID.

On LibreNMS 26.10 and later, the faults a rule finds on one device appear as one group. Expand the group to see each fault, such as each port, and whether only some are acknowledged.

## Work out why it fired

Tap an alert to open it:

- **Why it fired** shows the values the rule tests. **Show all fields** adds the rest.
- **Rule** shows the rule's condition, notes and procedure, with **Open rule** to read the full rule.
- **History** shows how often the alert has happened before. DashyNMS says when the history is incomplete or could not be read.
- **Notifications on this device** sits below the incident details, shows whether this rule and device currently notify you, and opens choices scoped to the device or rule. Changes save immediately on this device, and you can tap **Undo** in the confirmation message without changing acknowledgement state.
- **Open device** takes you to the device's page.

![Alert detail showing rule, history and local notifications](../images/alert-detail.png)

## Acknowledge

1. Swipe an alert in the list and choose **Acknowledge** (**Acknowledge group** for a group), or tap **Acknowledge** on the alert's page.
2. Add a note if you like, such as `Checking the uplink; next update 14:30`.

To handle several at once, press and hold one alert, tick the others and choose **Acknowledge** in the bar. One note covers them all.

Choose **Unacknowledge** the same way. On LibreNMS 26.10 and later, acknowledging in the list applies to the whole group. **Acknowledge fault** appears on a single fault only when LibreNMS can acknowledge it without touching its siblings.

DashyNMS reads the alert back afterwards and says what changed. If something was refused, your LibreNMS account may not have permission for that device.

## Share the list

Choose **Export as CSV** to share the alerts shown. Check the file before sending it, because it names your devices.

## See what a rule does

**More → Alert rules** lists each rule, what it matches and what it is alerting. Rules are read-only on the phone. A rule that tests a field your LibreNMS version has removed says what to use instead.
