# Shared optical and port diagnostics fixture

Synthetic LibreNMS 26.12 routes for #221, with example.net and documentation
addresses. `cases.json` records independent expected facts. Unlisted endpoints
return 404, and a test answers 403 on `resources/sensors` to check a restricted
account, which then reads the same rows through the device's health routes.

- **Optics:** a single-lane module, a four-lane one with a lane in warning, one
  critical and one without a reading, a module whose port isn't listed, two
  modules sharing an index, a reading at the "no light" value and one judged
  only by DashyNMS's own dBm threshold.
- **Discards:** a rising count past 2^63 beside a real zero, a counter reset with
  the other direction unreported, and a port that was never polled.
- **PoE history:** `cases.json` holds the error LibreNMS sends for a port without
  any. The test serves it, as the image comes from the Graphs fixture.
