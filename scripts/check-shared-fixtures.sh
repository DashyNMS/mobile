#!/usr/bin/env bash
# Checks the shared fixtures are byte-identical to DashyNMS/mcp's, which runs its MCP
# tools against the same files: device search (#596) for find_device, open alerts
# (#601) for active_alerts, the network overview (#600) for network_overview, the device
# fields for device_health (#634), device sensors (#603) for device_sensors and device
# resolution (DashyNMS/mcp#131) for every tool's device argument (#635). Both
# adapters are then held to one set of expectations from
# one response. Move a pin when upstream changes that fixture.
#
# Needs: gh (authenticated; DashyNMS/mcp is public).
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

# check <fixture directory> <DashyNMS/mcp commit> <files...>
check() {
  local name="$1" commit="$2"
  shift 2
  local upstream="tests/DashyNMS.Agent.Tests/Fixtures/${UPSTREAM_FIXTURE:-$name}"
  local local_dir="$ROOT/tests/DashyNMS.Mobile.Shared.Tests/Fixtures/$name"
  for file in "$@"; do
    gh api -H "Accept: application/vnd.github.raw" "repos/DashyNMS/mcp/contents/$upstream/$file?ref=$commit" > "$TMP/$file"
    if ! cmp -s "$TMP/$file" "$local_dir/$file"; then
      echo "::error::Fixtures/$name/$file differs from DashyNMS/mcp@$commit"
      diff "$TMP/$file" "$local_dir/$file" || true
      exit 1
    fi
  done
  echo "$name fixture matches DashyNMS/mcp@$commit."
}

# Batch 5 search includes bounded maintenance reads; DashyNMS/mcp#121 made the status
# words and the down scope follow the reported state.
check DeviceSearch bcdbd8f9300ec3fccfe66d76cc553a9d6f528bce \
  devices.json cases.json groups.json group-1.json scopes.json transport.json maintenance.json

# DashyNMS/mcp#124's squash merge on main.
check OpenAlerts c463e92a2ec7794a6f231bf6ccfd0ed9f41f50c3 \
  devices.json faults.json alerts.json cases.json transport.json

# DashyNMS/mcp#125's squash merge on main.
check NetworkOverview 7a84405254c57a2be7e35e1f7a296f163a5a7ed0 \
  devices.json faults.json ports.json system.json

# Complete health retains the shared device-field fixtures; mobile adds full-source HTTP cases.
UPSTREAM_FIXTURE=DeviceSummary check DeviceHealth bcdbd8f9300ec3fccfe66d76cc553a9d6f528bce \
  devices.json device-1.json device-2.json device-3.json device-4.json device-5.json \
  device-6.json cases.json transport.json

# DashyNMS/mcp#135 retains the sensor fixtures and updates effective-limit metadata.
check DeviceSensors a9032220aa18c3234d920f0503eba6de0348d6ba \
  README.md devices.json sensors.json health.json cases.json transport.json

# DashyNMS/mcp#134's rebase merge on main (DashyNMS/mcp#131).
check DeviceResolution ce4ec6219c1212e2584524ed7ac3643720ab5635 \
  README.md devices.json cases.json transport.json

# Scope catalogue reads the same device and group envelopes, without membership or maintenance.
UPSTREAM_FIXTURE=DeviceSearch check GroupsAndLocations a9032220aa18c3234d920f0503eba6de0348d6ba \
  devices.json groups.json

# Alert details and rule queries share these HTTP envelopes with MCP.
check AlertRules a9032220aa18c3234d920f0503eba6de0348d6ba \
  README.md cases.json routes.json

# Port, neighbour and endpoint trace HTTP inputs.
check PortLookups b27d507266447aa9e8f8e5a8ac065b6691f3d458 \
  README.md cases.json routes.json

# Device detail sections, paging and partial failures.
check DeviceDetails a9032220aa18c3234d920f0503eba6de0348d6ba \
  README.md cases.json routes.json

# Fleet port/device rankings and sensor overview.
check FleetRankings a9032220aa18c3234d920f0503eba6de0348d6ba \
  README.md cases.json routes.json

# Device/fleet timelines and historical alert occurrences.
check EventHistory 8e2d11efed158fc8429a4bc5bcded61e40e7375c \
  README.md routes.json incomplete.json

# Graylog relative-query messages and expected window counts.
check LogSearch a9032220aa18c3234d920f0503eba6de0348d6ba \
  README.md messages.json

# Unimus backups, diffs and recent-change envelopes.
check ConfigLookups bcdbd8f9300ec3fccfe66d76cc553a9d6f528bce \
  README.md routes.json

# Graph metadata, PNG/SVG envelopes and fixed MCP projections.
check Graphs b27d507266447aa9e8f8e5a8ac065b6691f3d458 \
  README.md routes.json expected-mcp.json

# Optical modules, port discards and missing PoE history (DashyNMS/mcp#221).
check Diagnostics b27d507266447aa9e8f8e5a8ac065b6691f3d458 \
  README.md cases.json routes.json
