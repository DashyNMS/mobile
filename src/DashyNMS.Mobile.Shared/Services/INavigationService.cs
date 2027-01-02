namespace DashyNMS.Mobile.Services;

/// <summary>Page navigation, so view models don't depend on MAUI's Shell.</summary>
public interface INavigationService
{
    /// <summary>Goes to <paramref name="route"/> (one of <see cref="Routes"/>), passing <paramref name="parameters"/> as query attributes.</summary>
    Task GoToAsync(string route, IDictionary<string, object>? parameters = null);
}

/// <summary>Shell routes. Absolute ("//...") routes replace the navigation stack.</summary>
public static class Routes
{
    public const string SignIn = "//signin";

    public const string Main = "//main";

    /// <summary>Back one page.</summary>
    public const string Back = "..";

    /// <summary>
    /// The Alerts page. Like the other tab routes, it's the tab when pinned
    /// and pushed onto More when not - see <see cref="AppPages.Resolve"/>.
    /// </summary>
    public const string Alerts = "//main/alerts";

    public const string Health = "//main/health";

    /// <summary>Fleet firmware vulnerabilities (#765, #776): tab when pinned, pushed onto More when not.</summary>
    public const string Vulnerabilities = "//main/vulnerabilities";

    /// <summary>Query attribute: a <c>VulnerabilityFilter</c>, for <see cref="Vulnerabilities"/> (#768).</summary>
    public const string VulnerabilityFilterParameter = "vulnerabilityfilter";

    /// <summary>One vulnerability finding detail (#765) - with <see cref="AdvisoryFindingParameter"/>.</summary>
    public const string VulnerabilityDetail = "vulnerabilitydetail";

    /// <summary>A device's Vulnerabilities section (#765) - with <see cref="DeviceIdParameter"/> and optional <see cref="AdvisoryCveParameter"/>.</summary>
    public const string DeviceVulnerabilities = "devicevulnerabilities";

    /// <summary>Settings, Vulnerability definitions (#776).</summary>
    public const string VulnerabilityDefinitionsSettings = "vulnerabilitydefinitionssettings";

    /// <summary>Query attribute: CVE identifier to pre-select on a device's Vulnerabilities page (#767).</summary>
    public const string AdvisoryCveParameter = "cve";

    /// <summary>Query attribute: <c>VulnerabilityFindingItem</c> for <see cref="VulnerabilityDetail"/>.</summary>
    public const string AdvisoryFindingParameter = "finding";

    /// <summary>Query attribute: comma-separated device ids for inspecting coverage gaps in Devices (#776).</summary>
    public const string DeviceIdsParameter = "deviceids";

    /// <summary>Query attribute: human-readable label for a <see cref="DeviceIdsParameter"/> filter (#776).</summary>
    public const string DeviceIdsLabelParameter = "deviceidslabel";

    /// <summary>The Intelligence chat: tab when pinned, pushed onto More when not. Must match <see cref="AppPages.TabRoute"/>.</summary>
    public const string Intelligence = "//main/tabintelligencepage";

    public const string Settings = "//main/settings";

    /// <summary>The More tab (#68): every page, and which are pinned to the tab bar.</summary>
    public const string More = "//main/more";

    /// <summary>A Settings section's own page (#67) - with <see cref="SettingsSectionParameter"/>.</summary>
    public const string SettingsSection = "settingssection";

    /// <summary>Query attribute: a <c>SettingsSection</c>, for <see cref="SettingsSection"/>.</summary>
    public const string SettingsSectionParameter = "section";

    /// <summary>The Devices tab - with <see cref="GroupParameter"/> or <see cref="LocationParameter"/>, filtered to it.</summary>
    public const string Devices = "//main/devices";

    /// <summary>Edit dashboard: ordering, removing and setting up the dashboard's cards.</summary>
    public const string CustomiseDashboard = "customisedashboard";

    /// <summary>The card picker - desktop's "Add widget" (#140).</summary>
    public const string AddCard = "addcard";

    /// <summary>Choosing the dashboard Sensors card's sensors.</summary>
    public const string PickSensors = "picksensors";

    /// <summary>A dashboard Top card's rows, ranking and title (#103).</summary>
    public const string TopCardSetUp = "topcard";

    /// <summary>Choosing the dashboard Graph card's device and graph.</summary>
    public const string PickGraph = "pickgraph";

    /// <summary>The geographical map of locations and their devices.</summary>
    public const string Map = "map";

    /// <summary>Searchable immediate location chooser, with its calling map instance.</summary>
    public const string MapLocations = "maplocations";
    public const string MapOwnerParameter = "mapowner";

    /// <summary>The network map: devices and the links between them, as a diagram (#86).</summary>
    public const string NetworkMap = "networkmap";

    /// <summary>Every CDP/LLDP link across the network.</summary>
    public const string Neighbours = "neighbours";

    /// <summary>One neighbour link (#121) - with <see cref="NeighbourLinkParameter"/>.</summary>
    public const string NeighbourLink = "neighbourlink";

    /// <summary>Query attribute: the <c>NeighbourLink</c> for <see cref="NeighbourLink"/>.</summary>
    public const string NeighbourLinkParameter = "link";

    /// <summary>The Neighbours page's groups (#98): add, reorder, delete.</summary>
    public const string NeighbourGroups = "neighbourgroups";

    /// <summary>One neighbour group - with <see cref="GroupIdParameter"/>, or a new one without.</summary>
    public const string NeighbourGroupEditor = "neighbourgroup";

    /// <summary>Query attribute: which neighbour group <see cref="NeighbourGroupEditor"/> changes.</summary>
    public const string GroupIdParameter = "group";

    /// <summary>The network-wide event and alert logs - or with <see cref="DeviceIdParameter"/> one device's event log (#118).</summary>
    public const string Logs = "logs";

    /// <summary>One event or alert log entry (#118) - with <see cref="LogEntryParameter"/> and <see cref="LogsListParameter"/>.</summary>
    public const string LogEntry = "logentry";

    /// <summary>Query attribute: the <c>LogEntryItem</c> for <see cref="LogEntry"/>.</summary>
    public const string LogEntryParameter = "logentry";

    /// <summary>Query attribute: the <c>LogsViewModel</c> whose chips the entry's "Only" sets.</summary>
    public const string LogsListParameter = "logslist";

    /// <summary>Query attribute: the event type an Event log card's See all opens <see cref="Logs"/> on; empty for every type.</summary>
    public const string LogTypeParameter = "logtype";

    /// <summary>Query attribute: true to open <see cref="Logs"/> on the alert log instead of the event log (#770).</summary>
    public const string LogAlertsParameter = "logalerts";

    /// <summary>Graylog messages - every device's, or with <see cref="DeviceIdParameter"/> one device's.</summary>
    public const string Graylog = "graylog";

    /// <summary>One Graylog message (#117) - with <see cref="GraylogMessageParameter"/> and <see cref="GraylogListParameter"/>.</summary>
    public const string GraylogMessage = "graylogmessage";

    /// <summary>A Device chip's chooser - Graylog's (#117) or Logs' (#118) - with <see cref="GraylogListParameter"/>.</summary>
    public const string GraylogDevice = "graylogdevice";

    /// <summary>Query attribute: the <c>GraylogMessageItem</c> for <see cref="GraylogMessage"/>.</summary>
    public const string GraylogMessageParameter = "graylogmessage";

    /// <summary>Query attribute: the <c>GraylogViewModel</c> whose Device chip the message sets, or the <c>IDeviceChipList</c> the chooser sets.</summary>
    public const string GraylogListParameter = "grayloglist";

    /// <summary>Query attribute: the stream id a Graylog card's See all opens <see cref="Graylog"/> on; empty for every stream.</summary>
    public const string GraylogStreamParameter = "stream";

    /// <summary>Query attribute: the time range, in seconds, a Graylog card's See all opens <see cref="Graylog"/> on.</summary>
    public const string GraylogRangeParameter = "range";

    /// <summary>Settings, Graylog.</summary>
    public const string GraylogSettings = "graylogsettings";

    /// <summary>Settings, Unimus (#21).</summary>
    public const string UnimusSettings = "unimussettings";

    /// <summary>A device's Config backups from Unimus (#21), with <see cref="DeviceIdParameter"/> and <see cref="DeviceNameParameter"/>.</summary>
    public const string UnimusBackups = "unimusbackups";

    /// <summary>One config backup, with <see cref="UnimusParameter"/> holding a <c>UnimusBackupRequest</c>.</summary>
    public const string UnimusBackup = "unimusbackup";

    /// <summary>Two backups compared, with <see cref="UnimusParameter"/> holding a <c>UnimusDiffRequest</c>.</summary>
    public const string UnimusDiff = "unimusdiff";

    /// <summary>Query attribute: what <see cref="UnimusBackup"/> or <see cref="UnimusDiff"/> shows.</summary>
    public const string UnimusParameter = "unimus";

    /// <summary>One device's backup details (#856), with <see cref="BackupParameter"/> holding a <c>BackupDeviceRequest</c>.</summary>
    public const string BackupDevice = "backupdevice";

    /// <summary>Devices' configurations compared (#856), with <see cref="BackupParameter"/> holding a <c>BackupCompareRequest</c>.</summary>
    public const string BackupCompare = "backupcompare";

    /// <summary>A device or version to choose for a comparison (#856), with <see cref="BackupParameter"/> holding a <c>BackupChoices</c>.</summary>
    public const string BackupPicker = "backuppicker";

    /// <summary>Query attribute: what <see cref="BackupDevice"/>, <see cref="BackupCompare"/> or <see cref="BackupPicker"/> shows.</summary>
    public const string BackupParameter = "backup";

    /// <summary>One line of a whole-network list (#134) - a BGP session, a wireless device - with <see cref="FleetRowParameter"/>.</summary>
    public const string FleetRow = "fleetrow";

    /// <summary>Query attribute: the <c>FleetRow</c> for <see cref="FleetRow"/>. With <see cref="DeviceGraphs"/>, the port the list can show beside itself instead.</summary>
    public const string FleetRowParameter = "fleetrow";

    /// <summary>Query attribute: the poller group ids, "0,2", whose overdue devices Device polling opens on (#840).</summary>
    public const string PollerGroupsParameter = "pollergroups";

    /// <summary>Query attribute: the names of <see cref="PollerGroupsParameter"/>, to say what the list is narrowed to.</summary>
    public const string PollerGroupNamesParameter = "pollergroupnames";

    /// <summary>What's new in this release (#159).</summary>
    public const string WhatsNew = "whatsnew";

    /// <summary>Whether to share error reports and usage (#216), asked once after sign-in.</summary>
    public const string DiagnosticsSharing = "diagnosticssharing";

    /// <summary>Settings, Sensor definitions (#209).</summary>
    public const string SensorDefinitionsSettings = "sensordefinitions";

    /// <summary>Health thresholds, pushed from Settings.</summary>
    public const string Thresholds = "thresholds";

    public const string IntelligenceSettings = "intelligencesettings";

    /// <summary>Open-source licences, pushed from Settings › About (#164).</summary>
    public const string Licences = "licences";

    /// <summary>Network Search (#129) - with <see cref="NetworkSearchQueryParameter"/>, searching for it at once.</summary>
    public const string NetworkSearch = "networksearch";

    /// <summary>Query attribute: what <see cref="NetworkSearch"/> searches for when it opens.</summary>
    public const string NetworkSearchQueryParameter = "query";

    /// <summary>The user guide's contents list and search (#668).</summary>
    public const string Help = "help";

    /// <summary>One page of the user guide, with <see cref="HelpTopicParameter"/>.</summary>
    public const string HelpArticle = "helparticle";

    /// <summary>Query attribute: the <c>HelpTopic</c> for <see cref="HelpArticle"/>.</summary>
    public const string HelpTopicParameter = "helptopic";

    /// <summary>Settings › Notifications › Add a rule (#167): a rule on every device for the chosen mode's list.</summary>
    public const string AddNotifyRule = "addnotifyrule";

    /// <summary>LibreNMS's device groups (#842).</summary>
    public const string Groups = "groups";

    /// <summary>LibreNMS's locations (#842).</summary>
    public const string Locations = "locations";

    /// <summary>One device group or location (#842), with <see cref="PlaceParameter"/>.</summary>
    public const string Place = "place";

    /// <summary>Query attribute: a <c>PlaceRef</c>, for <see cref="Place"/>.</summary>
    public const string PlaceParameter = "place";

    /// <summary>Creates or edits a device group (#842), with <see cref="PlaceIdParameter"/>: 0 for a new one.</summary>
    public const string GroupEditor = "groupeditor";

    /// <summary>Creates or edits a location (#842), with <see cref="PlaceIdParameter"/>: 0 for a new one.</summary>
    public const string LocationEditor = "locationeditor";

    /// <summary>Query attribute: a device group's or location's id, for its form.</summary>
    public const string PlaceIdParameter = "placeid";

    /// <summary>LibreNMS's alert rules (#22).</summary>
    public const string AlertRules = "alertrules";

    /// <summary>One alert rule, with <see cref="RuleIdParameter"/> (#22).</summary>
    public const string AlertRule = "alertrule";

    /// <summary>One alert template, with <see cref="TemplateIdParameter"/> (#22).</summary>
    public const string AlertTemplate = "alerttemplate";

    /// <summary>LibreNMS's alert templates (#845).</summary>
    public const string AlertTemplates = "alerttemplates";

    /// <summary>Creates or edits an alert rule (#844), with <see cref="RuleIdParameter"/>: 0 for a new one.</summary>
    public const string RuleEditor = "ruleeditor";

    /// <summary>One condition of the rule being edited, with <see cref="RuleConditionParameter"/>.</summary>
    public const string RuleCondition = "rulecondition";

    /// <summary>Query attribute: a <c>RuleConditionRequest</c>, for <see cref="RuleCondition"/>.</summary>
    public const string RuleConditionParameter = "condition";

    /// <summary>The field a condition tests, with <see cref="RuleFieldParameter"/>.</summary>
    public const string RuleField = "rulefield";

    /// <summary>Query attribute: a <c>RuleFieldRequest</c>, for <see cref="RuleField"/>.</summary>
    public const string RuleFieldParameter = "field";

    /// <summary>What a rule covers, which rules use a template, or the devices in a group, with <see cref="ChecklistParameter"/>.</summary>
    public const string Checklist = "checklist";

    /// <summary>Query attribute: a <c>ChecklistRequest</c>, for <see cref="Checklist"/>.</summary>
    public const string ChecklistParameter = "checklist";

    /// <summary>Creates or edits an alert template (#845), with <see cref="TemplateIdParameter"/>: 0 for a new one.</summary>
    public const string TemplateEditor = "templateeditor";

    /// <summary>Query attribute: which graph <see cref="DeviceGraphs"/> opens on - the one tapped (#119); else its first.</summary>
    public const string GraphParameter = "graph";

    /// <summary>Query attribute: the <see cref="DesktopNMS.Core.Models.GraphTimeRangePreset"/> that graph was shown over.</summary>
    public const string GraphRangeParameter = "graphrange";

    /// <summary>Query attribute: an alert rule's id, for <see cref="AlertRule"/>.</summary>
    public const string RuleIdParameter = "rule";

    /// <summary>Query attribute: an alert template's id, for <see cref="AlertTemplate"/>.</summary>
    public const string TemplateIdParameter = "template";

    /// <summary>Query attribute: a device group's name (or the "not in a group" key), for <see cref="Devices"/>.</summary>
    public const string GroupParameter = "group";

    /// <summary>Query attribute: a location's name, for <see cref="Devices"/> or <see cref="Map"/>.</summary>
    public const string LocationParameter = "location";

    /// <summary>Query attribute: a <c>DeviceState</c> to show only, for <see cref="Devices"/>.</summary>
    public const string StateParameter = "state";

    /// <summary>Query attribute: "critical", "warning" or "acknowledged" to show only, for <see cref="Alerts"/>.</summary>
    public const string AlertFilterParameter = "show";

    public const string DeviceDetail = "device";

    /// <summary>Query attribute carrying the device id for <see cref="DeviceDetail"/>.</summary>
    public const string DeviceIdParameter = "id";

    /// <summary>Adds a device (#843).</summary>
    public const string AddDevice = "adddevice";

    /// <summary>Edits, renames or deletes a device (#843), with <see cref="DeviceIdParameter"/>.</summary>
    public const string EditDevice = "editdevice";

    /// <summary>One text field of a device being edited, with <see cref="DeviceFormParameter"/> holding a <c>DeviceTextRequest</c>.</summary>
    public const string DeviceText = "devicetext";

    /// <summary>A device's poller group or port matching, with <see cref="DeviceFormParameter"/> holding a <c>DeviceChoiceRequest</c>.</summary>
    public const string DeviceChoice = "devicechoice";

    /// <summary>A device's SNMP settings, with <see cref="DeviceFormParameter"/> holding a <c>DeviceSnmpRequest</c>.</summary>
    public const string DeviceSnmp = "devicesnmp";

    /// <summary>Query attribute: what <see cref="DeviceText"/>, <see cref="DeviceChoice"/> or <see cref="DeviceSnmp"/> is for.</summary>
    public const string DeviceFormParameter = "deviceform";

    /// <summary>One Device View section - with <see cref="DeviceIdParameter"/> and <see cref="SectionParameter"/>.</summary>
    public const string DeviceSection = "devicesection";

    /// <summary>A device's graphs - or, with <see cref="PortParameter"/>, one port's.</summary>
    public const string DeviceGraphs = "devicegraphs";

    public const string Maintenance = "maintenance";

    /// <summary>Query attribute: the poller group id <see cref="Maintenance"/> is for (#863), with <see cref="DeviceNameParameter"/> its name.</summary>
    public const string PollerGroupParameter = "pollergroup";

    /// <summary>What a device depends on (#841), with <see cref="DeviceIdParameter"/> and <see cref="DeviceNameParameter"/>.</summary>
    public const string EditParents = "editparents";

    /// <summary>One alert - with <see cref="AlertKeyParameter"/>, and <see cref="DeviceIdParameter"/> when known.</summary>
    public const string AlertDetail = "alert";

    /// <summary>Old numeric query attribute; never resolve it against the current alert source.</summary>
    public const string AlertIdParameter = "alertid";

    public const string AlertKeyParameter = "alertkey";
    public const string AlertGroupKeyParameter = "alertgroup";
    public const string AlertNoticeParameter = "alertnotice";

    /// <summary>Query attribute: a <c>DeviceSection</c>.</summary>
    public const string SectionParameter = "section";

    /// <summary>Query attribute: the device's name, for titles.</summary>
    public const string DeviceNameParameter = "name";

    /// <summary>
    /// Query attribute: several devices for <see cref="Maintenance"/> at once (#85) -
    /// a list of <c>(int Id, string Name)</c>.
    /// </summary>
    public const string DevicesParameter = "devices";

    /// <summary>An Event log or Graylog card's Spotlight (#270), with <see cref="WidgetIdParameter"/>.</summary>
    public const string SpotlightPicker = "spotlightpicker";

    /// <summary>Query attribute: which dashboard card <see cref="PickSensors"/> or <see cref="PickGraph"/> sets up (#87).</summary>
    public const string WidgetIdParameter = "widget";

    /// <summary>Query attribute: where on the dashboard the card picker adds, counted from the top; absent for the bottom (#145).</summary>
    public const string PositionParameter = "position";

    /// <summary>Query attribute: a port's ifName, for <see cref="DeviceGraphs"/>.</summary>
    public const string PortParameter = "port";

    /// <summary>Query attribute: the port's display name, for titles.</summary>
    public const string PortNameParameter = "portname";

    /// <summary>Query attribute: a transceiver's ENTITY-MIB index to select on <see cref="DeviceSection"/> (#771, #772).</summary>
    public const string EntityIndexParameter = "entityindex";

    /// <summary>Query attribute: a sensor class (e.g. "dbm") to select on <see cref="Health"/> (#772).</summary>
    public const string HealthCategoryParameter = "category";
}

public static class NavigationServiceExtensions
{
    /// <summary>An alert's own page - what tapping an alert anywhere opens.</summary>
    public static Task GoToAlertAsync(this INavigationService navigation, DesktopNMS.Core.Models.Alert alert) =>
        navigation.GoToAsync(Routes.AlertDetail, new Dictionary<string, object>
        {
            [Routes.AlertKeyParameter] = alert.Identity.ToString(),
            [Routes.DeviceIdParameter] = alert.DeviceId,
        });
}
