using DashyNMS.Mobile.Services;
using DashyNMS.Mobile.ViewModels;

namespace DashyNMS.Mobile.Tests;

public sealed class MoreColumnsTests
{
    [Theory]
    [InlineData(358, 1.0, 2)]   // Duo outer portrait
    [InlineData(370, 1.0, 2)]   // iPhone 18 Pro portrait
    [InlineData(562, 1.0, 3)]   // Duo outer landscape
    [InlineData(637, 1.0, 3)]   // Duo inner portrait
    [InlineData(788, 1.0, 4)]   // iPad A16 portrait
    [InlineData(835, 1.0, 4)]   // Duo inner landscape
    [InlineData(1148, 1.0, 5)]  // iPad A16 landscape
    [InlineData(370, 1.6, 1)]   // Enlarged Dynamic Type drops to 1 column
    public void Launchpad_columns_adapt_to_width_and_text_scale(double width, double textScale, int expected) =>
        Assert.Equal(expected, MoreColumns.Count(width, textScale));

    [Fact]
    public void Every_more_item_exposes_its_existing_app_page_icon()
    {
        foreach (var page in AppPages.All)
        {
            var item = new MoreItem(page);
            Assert.Equal(AppPages.Icon(page), item.Icon);
            Assert.StartsWith("tab_", item.Icon);
        }
    }
}
