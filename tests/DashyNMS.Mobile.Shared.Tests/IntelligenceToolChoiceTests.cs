using DashyNMS.Mobile.Intelligence;

namespace DashyNMS.Mobile.Tests;

/// <summary>
/// Each question's tools and lookup limit (#637), over the phone's real tool definitions, with each
/// definition costed as the conversation costs it where the model can't count.
/// </summary>
public sealed class IntelligenceToolChoiceTests
{
    private static readonly IReadOnlyList<IntelligenceLookup> Tools =
        new CompactNetworkLookups(Fakes.Client(), Fakes.Settings(), Fakes.Session()).Create();

    private static int Estimate(string text) => IntelligenceConversationViewModel.Estimate(text);

    private static IntelligenceBudget Budget(int context, int instructions = 600, int prompt = 40, int output = 300) => new(
        context, instructions, prompt, output, Estimate(IntelligenceConversationViewModel.SampleResult),
        Tools.ToDictionary(t => t.Name, t => Estimate(IntelligenceConversationViewModel.Definition(t.Name, t.Purpose, t.Parameters))));

    private static IntelligenceChoice Choose(string question, int context = 4096, string? spotlight = null, params string[] earlier)
        => IntelligenceToolChoice.Choose(question, earlier, spotlight, Tools, Budget(context));

    private static string[] Names(IntelligenceChoice choice) => choice.Tools.Select(t => t.Name).ToArray();

    public static TheoryData<string, string> StarterQuestions() => new()
    {
        { "How is the network doing?", "network_overview" },
        { "What changed in the last 24 hours?", "what_changed" },
        { "Which devices need attention first?", "find_device" },
        { "What's alerting right now?", "active_alerts" },
        { "Which ports are counting the most errors?", "top_errors" },
        { "Which interfaces are busiest?", "top_interfaces" },
        { "Which devices have been up the longest?", "find_device" },
        { "Which alerts affect the most devices?", "active_alerts" },
        { "Are any links close to capacity?", "top_interfaces" },
        { "Are there any temperature or fan problems?", "health_overview" },
        { "Which devices are currently unreachable?", "find_device" },
        { "Summarise the highest-priority open alerts.", "active_alerts" },
    };

    [Fact]
    public void Every_starter_question_is_covered_here()
    {
        var rotation = new IntelligenceStarterQuestions();
        var all = Enumerable.Range(0, 3).SelectMany(_ => rotation.Next(true, true)).ToArray();
        Assert.Equal(all.Order(), StarterQuestions().Select(r => (string)r[0]).Order());
    }

    [Theory]
    [MemberData(nameof(StarterQuestions))]
    public void Each_starter_question_gets_the_tool_it_needs_within_4096_tokens(string question, string tool)
    {
        var choice = Choose(question);

        Assert.Contains(tool, Names(choice));
        Assert.Equal(2, choice.MaxLookups);
        var budget = Budget(4096);
        Assert.True(choice.Tools.Sum(t => budget.Tools[t.Name]) + choice.MaxLookups * budget.Result <= budget.Room || choice.Tools.Count == 1);
    }

    [Fact]
    public void A_question_naming_a_device_gets_the_device_tools()
    {
        var choice = Choose("What OS is core-sw1 running?");

        Assert.Equal("device_health", Names(choice)[0]);
    }

    [Theory]
    [InlineData("What changed on core-sw1 since yesterday?", "what_changed")]
    [InlineData("Show device events and outages", "device_events")]
    [InlineData("Show the network event log", "network_events")]
    [InlineData("Show the busiest interfaces by bandwidth", "top_interfaces")]
    [InlineData("Show the top errors", "top_errors")]
    [InlineData("Which devices carry most traffic?", "top_devices")]
    [InlineData("Which devices are carrying most traffic?", "top_devices")]
    [InlineData("Which devices are down?", "find_device")]
    [InlineData("Give a health overview of overheating sensors", "health_overview")]
    [InlineData("Which devices does CVE-2026-12345 affect?", "firmware_vulnerabilities")]
    [InlineData("Which vulnerabilities need review first?", "firmware_vulnerabilities")]
    [InlineData("Which devices couldn't be assessed?", "firmware_vulnerabilities")]
    [InlineData("What firmware version is it running?", "device_health")]
    [InlineData("What is in its inventory?", "device_details")]
    [InlineData("Which VLANs are on this switch?", "device_details")]
    [InlineData("What is the port duplex and VLAN?", "port_status")]
    [InlineData("Show LLDP neighbours", "device_neighbours")]
    [InlineData("Trace where this MAC is plugged in", "trace_endpoint")]
    [InlineData("Why did this alert fire?", "alert_details")]
    [InlineData("Which rules are noisiest?", "alert_rules")]
    [InlineData("Which groups and locations are available?", "list_groups_and_locations")]
    [InlineData("Which sensors are too hot?", "device_sensors")]
    [InlineData("Are the fans on 198.51.100.4 OK?", "device_sensors")]
    [InlineData("Find the switches at the lab site", "find_device")]
    [InlineData("Show the transceivers in this switch", "device_details")]
    [InlineData("Which QSFP28 modules are fitted?", "device_details")]
    [InlineData("Which SFP28s are fitted?", "device_details")]
    [InlineData("Which SFP+ modules are fitted?", "device_details")]
    [InlineData("Is this interface dropping packets?", "port_status")]
    [InlineData("Graph the PoE history of port 7", "graph")]
    public void A_question_gets_the_tool_its_words_point_to(string question, string tool)
        => Assert.Equal(tool, Names(Choose(question))[0]);

    [Fact]
    public void A_location_follow_up_does_not_become_an_endpoint_trace_without_trace_language()
    {
        var choice = Choose("And where is it now?", 4096, null, "What hardware is the edge router?");
        Assert.Equal("find_device", Names(choice)[0]);
        Assert.DoesNotContain("trace_endpoint", Names(choice));
    }

    [Theory]
    [InlineData("Read QSFP28 readings on core-sw1")]
    [InlineData("Show the SFP28 light levels on core-sw1")]
    [InlineData("Show me core-sw1's transceivers")]
    public void A_module_type_and_a_device_name_offer_the_module_details(string question)
        => Assert.Equal("device_details", Names(Choose(question))[0]);

    [Fact]
    public void A_question_about_devices_dropping_offline_is_not_taken_for_one_about_packets()
        => Assert.Equal("network_overview", Names(Choose("Has anything dropped?"))[0]);

    [Fact]
    public void A_question_about_light_levels_can_look_across_the_network_and_at_one_device()
    {
        var names = Names(Choose("Which optics are closest to their limits?"));
        Assert.Contains("health_overview", names);
        Assert.Contains("device_sensors", names);
    }

    [Fact]
    public void A_question_that_names_nothing_starts_with_the_overview_and_alerts()
    {
        var choice = Choose("Hello", 8192);

        Assert.Equal(["network_overview", "active_alerts"], Names(choice).Take(2));
    }

    [Fact]
    public void A_spotlight_chat_offers_the_device_tools_for_a_question_that_names_none()
    {
        var plain = Choose("Anything I should know?", 8192);
        var spotlit = Choose("Anything I should know?", 8192, spotlight: "core-sw1");

        Assert.DoesNotContain("device_health", Names(plain));
        Assert.Contains("device_health", Names(spotlit));
        Assert.Contains("device_sensors", Names(spotlit));
    }

    [Fact]
    public void A_follow_up_keeps_the_subject_of_the_question_before()
    {
        var choice = Choose("And its sensors?", 8192, null, "How is core-sw1 doing?");

        Assert.Equal("device_sensors", Names(choice)[0]);
        Assert.Contains("device_health", Names(choice));
    }

    [Fact]
    public void The_tools_a_description_names_come_along_when_they_fit()
    {
        var choice = Choose("How is the network doing?", 8192);

        // The overview now brings its implemented ranking tools along with search and alerts.
        Assert.Equal(["network_overview", "find_device", "active_alerts"], Names(choice).Take(3));
        Assert.Contains("top_interfaces", Names(choice));
        Assert.DoesNotContain("top_interfaces", choice.NotOffered);
        Assert.DoesNotContain("find_device", choice.NotOffered);
    }

    [Fact]
    public void A_larger_context_gets_more_lookups_and_more_tools()
    {
        var small = Choose("Which open alerts need attention?", 4096);
        var large = Choose("Which open alerts need attention?", 8192);

        Assert.Equal(2, small.MaxLookups);
        Assert.True(large.MaxLookups > small.MaxLookups);
        Assert.True(large.Tools.Count >= small.Tools.Count);
    }

    [Fact]
    public void Private_cloud_computes_context_holds_every_tool_and_up_to_desktops_limit()
    {
        var choice = Choose("Which open alerts need attention?", 32_000);

        Assert.InRange(choice.MaxLookups, 3, IntelligenceToolChoice.DesktopLookups);
        Assert.Equal(IntelligenceToolChoice.DesktopLookups, IntelligenceToolChoice.Choose("x", [], null, Tools, Budget(1_000_000)).MaxLookups);
    }

    [Fact]
    public void A_context_too_small_for_more_still_gets_one_tool_and_two_lookups()
    {
        var choice = IntelligenceToolChoice.Choose("Which open alerts need attention?", [], null, Tools, Budget(4096, instructions: 3000));

        Assert.Equal("active_alerts", Assert.Single(choice.Tools).Name);
        Assert.Equal(2, choice.MaxLookups);
    }

    [Theory]
    [InlineData("Is OSPF up between the cores?")]
    [InlineData("Which alert template does the rule use?")]
    public void Short_cues_match_whole_words_only(string question)
    {
        var choice = Choose(question, 8192);

        Assert.DoesNotContain("device_health", Names(choice).Take(1));
        Assert.DoesNotContain("device_sensors", Names(choice).Take(1));
    }

    [Fact]
    public void Only_named_tools_the_question_doesnt_get_are_not_offered()
    {
        var choice = Choose("What OS is core-sw1 running?");

        Assert.All(choice.NotOffered, name => Assert.DoesNotContain(name, Names(choice)));
        Assert.All(choice.NotOffered, name => Assert.Contains(choice.Tools, t => t.NamedTools.Contains(name)));
    }
}
