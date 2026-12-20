using DashyNMS.Mobile.Dashboard;
using DashyNMS.Mobile.DeviceSections;
using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using NSubstitute;
using Xunit;

namespace DashyNMS.Mobile.Shared.Tests;

/// <summary>
/// Regression tests for Device Detail scaling breakpoints, packed multi-column
/// card geometry and compact section-row formatting (#790, #791).
/// </summary>
public sealed class DeviceDetailLayoutTests
{
    [Theory]
    [InlineData(342, false)] // iPhone 18 Pro portrait inner card width
    [InlineData(338, false)] // iPhone Duo outer portrait inner card width
    [InlineData(519, false)]
    [InlineData(520, true)]  // Threshold
    [InlineData(546, true)]  // iPhone Duo outer landscape
    [InlineData(609, true)]  // iPhone Duo inner portrait
    [InlineData(720, true)]  // iPad A16 landscape split detail pane
    public void HeaderActionsSwitchToHorizontalAt520(double width, bool expectedHorizontal) =>
        Assert.Equal(expectedHorizontal, DeviceDetailLayout.UseHorizontalActions(width));

    [Theory]
    [InlineData(370, 1)] // iPhone 18 Pro portrait
    [InlineData(448, 1)] // iPad A16 portrait split detail pane
    [InlineData(559, 1)]
    [InlineData(560, 2)] // Threshold
    [InlineData(574, 2)] // iPhone Duo outer landscape
    [InlineData(637, 2)] // iPhone Duo inner portrait
    [InlineData(748, 2)] // iPad A16 landscape split detail pane
    public void DevicePropertyColumnsSwitchToTwoAt560(double width, int expectedColumns) =>
        Assert.Equal(expectedColumns, DeviceDetailLayout.PropertyColumns(width));

    [Theory]
    [InlineData(370, 2)] // iPhone 18 Pro portrait -> 2x2
    [InlineData(366, 2)] // iPhone Duo outer portrait -> 2x2
    [InlineData(448, 2)] // iPad A16 portrait split -> EvenRows drops 3 to 2x2
    [InlineData(574, 4)] // iPhone Duo outer landscape -> 1x4
    [InlineData(637, 4)] // iPhone Duo inner portrait -> 1x4
    [InlineData(748, 4)] // iPad A16 landscape split -> 1x4
    public void QuickViewTilesResolveToOneByFourFromDuoOuterLandscape(double width, int expectedColumns)
    {
        var (columns, _) = DashboardGridLayout.ResolveColumns(
            width,
            cards: 4,
            minColumnWidth: DeviceDetailLayout.QuickViewMinColumnWidth,
            gap: 8,
            maxColumns: 4,
            evenRows: true);

        Assert.Equal(expectedColumns, columns);
    }

    [Theory]
    [InlineData(370, 1)] // iPhone 18 Pro portrait
    [InlineData(448, 1)] // iPad A16 portrait split
    [InlineData(574, 1)] // iPhone Duo outer landscape
    [InlineData(637, 2)] // iPhone Duo inner portrait -> unlocked 2-column grid (#791)
    [InlineData(748, 2)] // iPad A16 landscape split -> 2-column grid
    public void SectionCardsUnlockTwoColumnsOnDuoInnerPortrait(double width, int expectedColumns)
    {
        var (columns, _) = DashboardGridLayout.ResolveColumns(
            width,
            cards: 8,
            minColumnWidth: DeviceDetailLayout.SectionMinColumnWidth,
            gap: 12,
            maxColumns: 3);

        Assert.Equal(expectedColumns, columns);
    }

    [Fact]
    public void PackedSectionCardsDoNotStretchShortCardsBesideTallNeighbours()
    {
        var heights = new double[] { 240, 72, 160, 210 };
        var arrangement = DashboardGridLayout.Arrange(
            availableWidth: 748,
            cardTypes: ["", "", "", ""],
            naturalHeights: heights,
            minColumnWidth: DeviceDetailLayout.SectionMinColumnWidth,
            gap: 12,
            maxColumns: 3,
            packColumns: true);

        Assert.Equal(2, arrangement.Columns);
        // Active alerts (index 1, 72 pt) stays at natural height instead of stretching to 240 pt.
        Assert.Equal(72, arrangement.Frames[1].Height);
        // Availability (index 2, 160 pt) packs directly under Active alerts in column 1 (72 + 12 = 84).
        Assert.Equal(arrangement.Frames[1].X, arrangement.Frames[2].X);
        Assert.Equal(84, arrangement.Frames[2].Y);
    }

    [Fact]
    public void SectionRowCompactFormattingBuildsConciseCaptions()
    {
        var neighbour = new SectionRow("dist-sw-01.example.net")
        {
            NeighbourLayout = true,
            Subtitle = "Te1/0/1 → Te1/1/1",
            Value = "CDP",
            Detail = "C9300-48P",
            Fields =
            [
                new SectionField("Speed", "10 Gb/s"),
                new SectionField("Traffic in", "4.6 Gb/s"),
                new SectionField("Traffic out", "1.9 Gb/s"),
            ],
        };

        Assert.Equal("Te1/0/1 → Te1/1/1 · C9300-48P · 10 Gb/s", neighbour.NeighbourCompactMeta);
        Assert.Equal("↓ 4.6 Gb/s  ↑ 1.9 Gb/s", neighbour.NeighbourCompactTraffic);

        var sensor = new SectionRow("Inlet")
        {
            SensorLayout = true,
            SensorKind = "Temperature",
            Subtitle = "Limits 5 to 70 °C",
            Value = "32 °C",
            SensorStatusText = "OK",
        };

        Assert.Equal("Temperature · Limits 5 to 70 °C", sensor.SensorCompactMeta);

        var port = new SectionRow("Te1/1/2")
        {
            PortTrafficIn = "3.8 Gb/s",
            PortTrafficOut = "1.6 Gb/s",
        };

        Assert.Equal("↓ 3.8 Gb/s  ↑ 1.6 Gb/s", port.PortCompactTraffic);
        Assert.True(port.HasPortCompactTraffic);

        var downPort = new SectionRow("Gi1/0/5")
        {
            PortTrafficIn = "Not shown",
            PortTrafficOut = "Unavailable",
        };

        Assert.Null(downPort.PortCompactTraffic);
        Assert.False(downPort.HasPortCompactTraffic);

        var downNeighbour = new SectionRow("branch-sw-01.example.net")
        {
            NeighbourLayout = true,
            Subtitle = "Gi1/0/9 → Gi0/1",
            Fields =
            [
                new SectionField("Local port state", "Down"),
                new SectionField("Speed", "Unknown"),
                new SectionField("Traffic in", "Unknown"),
                new SectionField("Traffic out", "Unknown"),
            ],
        };

        Assert.Contains("Port Down", downNeighbour.NeighbourCompactMeta);
        Assert.DoesNotContain("Unknown", downNeighbour.NeighbourCompactMeta);
        Assert.Null(downNeighbour.NeighbourCompactTraffic);

        var unknownStateNeighbour = new SectionRow("branch-sw-02.example.net")
        {
            NeighbourLayout = true,
            Subtitle = "Gi1/0/10 → Gi0/2",
            Fields = [new SectionField("Local port state", "State unknown")],
        };

        Assert.Contains("Port state unknown", unknownStateNeighbour.NeighbourCompactMeta);

        var inactiveNeighbour = new SectionRow("branch-sw-03.example.net")
        {
            NeighbourLayout = true,
            Subtitle = "Gi1/0/11 → Gi0/3",
            Fields = [new SectionField("Local port state", "Not active")],
        };

        Assert.Contains("Link not active", inactiveNeighbour.NeighbourCompactMeta);

        var warningResource = new SectionRow("System memory")
        {
            ResourceLayout = true,
            Subtitle = "14.4 GB of 16 GB",
            Status = RowStatus.Warning,
        };

        Assert.Equal("14.4 GB of 16 GB · Warning", warningResource.ResourceCompactDetail);
    }

    [Theory]
    [InlineData(342, 1.0, 4)]
    [InlineData(342, 1.4, 2)]
    [InlineData(720, 1.0, 4)]
    [InlineData(720, 1.35, 4)]
    public void HeaderActionsReflowToTwoByTwoAtLargeDynamicType(double width, double fontScale, int expectedColumns) =>
        Assert.Equal(expectedColumns, DeviceDetailLayout.ActionColumns(width, fontScale));

    [Fact]
    public void DevicePropertiesUseSingularLabelForOneHiddenProperty()
    {
        var settings = Substitute.For<ISettingsStore>();
        settings.Current.Returns(new AppSettings());
        var vm = new DeviceDetailViewModel(
            Substitute.For<ILibreNmsClient>(),
            settings,
            Substitute.For<ILauncherService>(),
            new DeviceBookmarks(settings, TimeProvider.System),
            Substitute.For<IDialogService>(),
            Substitute.For<INavigationService>())
        {
            Device = new Device
            {
                DeviceId = 2,
                Hostname = "edge-fw-01.example.net",
                SysName = "edge-fw-01-alt.example.net",
                Ip = "192.0.2.1",
                Os = "pfsense",
                Hardware = "Netgate 8200",
                Location = "DC1, London",
                Serial = "NG8200-001",
            },
        };

        Assert.Equal(1, vm.HiddenPropertyCount);
        Assert.Equal("Show 1 more detail", vm.MorePropertiesText);
    }

    [Fact]
    public void DevicePropertiesCollapseSecondaryMetadataUntilExpanded()
    {
        var settings = Substitute.For<ISettingsStore>();
        settings.Current.Returns(new AppSettings());
        var vm = new DeviceDetailViewModel(
            Substitute.For<ILibreNmsClient>(),
            settings,
            Substitute.For<ILauncherService>(),
            new DeviceBookmarks(settings, TimeProvider.System),
            Substitute.For<IDialogService>(),
            Substitute.For<INavigationService>())
        {
            Device = new Device
            {
                DeviceId = 1,
                Hostname = "core-sw-01.example.net",
                Ip = "192.0.2.10",
                Os = "iosxe",
                Version = "17.12.3",
                Hardware = "C9500-24Y4C",
                Serial = "FOC2600X1AB",
                Type = "network",
                Location = "DC1, London",
                Contact = "netops@example.net",
                SysObjectId = ".1.3.6.1.4.1.9.1.2494",
                SysDescr = "C9500-24Y4C, 17.12.3",
            },
        };

        Assert.True(vm.HasHiddenProperties);
        Assert.Equal(4, vm.VisibleProperties.Count);
        Assert.Equal(["IP address", "Operating system", "Hardware", "Location"], vm.VisibleProperties.Select(p => p.Key));
        Assert.Equal(vm.Properties.Count - 4, vm.HiddenPropertyCount);
        Assert.Equal($"Show {vm.HiddenPropertyCount} more details", vm.MorePropertiesText);

        vm.ToggleAllPropertiesCommand.Execute(null);
        Assert.True(vm.ShowAllProperties);
        Assert.Equal(vm.Properties.Count, vm.VisibleProperties.Count);
        Assert.Equal(0, vm.HiddenPropertyCount);
        Assert.Equal("Show fewer details", vm.MorePropertiesText);
    }
}
