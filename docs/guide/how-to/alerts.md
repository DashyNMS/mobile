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

**More → Alert rules** lists each rule, what it matches and what it is alerting. Tap a rule to read it. A rule that tests a field your LibreNMS version has removed says what to use instead.

## Create or change a rule

Rules belong to LibreNMS, so a change here affects everyone who uses your server.

1. Open **More → Alert rules** and tap **New rule** (+), or open a rule and tap **Edit** (the pencil).
2. Give it a name and a severity.
3. Under **Alert when**, tap **Add condition** and choose a field, a test and a value. Field names are LibreNMS's own, and only those your server has are offered. Tap **All of these match** to change it to any.
4. Use **Add group** for conditions that belong together, such as "port is down and (type is network or type is firewall)". Tap a group to change or remove it.
5. Tap the row under **Applies to** to tick devices, groups and locations. Tick nothing to cover every device, or turn on **Everything except what's ticked**.
6. Tap **Save**. Going back without saving discards your changes.

![Editing an alert rule's conditions](../images/rule-editor.png)

If somebody else changed the rule after you opened it, DashyNMS asks before replacing their changes.

To turn a rule on or off, open it and use **Enabled**, which saves straight away. **Delete rule** is at the bottom of the same page and asks first.

Some things stay in LibreNMS, because its API can't set them safely:

- **Who is told, and when.** Delays, repeats and the rule's operation are set on LibreNMS's own rule page.
- **Mute alerts.** You can't mute a rule here. A rule that still has LibreNMS's old **Mute alerts** setting loses it on any save, and DashyNMS warns you first.

## Create or change an alert template

A template is the text of the notifications LibreNMS sends.

1. In **More → Alert rules**, tap **Alert templates**, then **New template** (+), or open one and tap **Edit**.
2. Write the titles and the body. Tap a name under **Insert** to add a value such as the hostname at the cursor.
3. Tap **Preview** to read it with sample values. LibreNMS fills in the real ones when it sends an alert.
4. Tap the row under **Used by** to tick the rules that use it.
5. Tap **Save**. LibreNMS checks the template, and if it has a mistake its message appears at the top and nothing is saved.

![Previewing an alert template with sample values](../images/template-editor.png)

Rules without a template of their own use LibreNMS's **Default Alert Template**. A template can only be deleted in LibreNMS.

If your LibreNMS account isn't allowed to change rules or templates, those buttons are turned off and the page says why.
