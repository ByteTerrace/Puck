using Puck.Input.Devices;
using Puck.Platform.Linux.Gamepad;

namespace Puck.Platform.Linux.Tests;

/// <summary>What Steam says about controllers, read as SDL reads it.</summary>
public sealed class SteamEnvironmentLawTests {
    [Fact]
    public void The_listing_names_the_controller_behind_each_slot() {
        var pads = SteamPadListing.Parse(text: Nodes.Listing(Nodes.ListedSwitchPro, Nodes.ListedEightBitDo, Nodes.ListedDualSense, Nodes.ListedDeck));

        Assert.Equal(expected: [GamepadType.SwitchPro, GamepadType.Unknown, GamepadType.PlayStation5, GamepadType.SteamDeck], actual: Enumerable.Range(count: 4, start: 0).Select(selector: slot => pads[slot].Family));
        Assert.Equal(expected: 0x0001020000000003UL, actual: pads[1].Handle);
        Assert.Equal(expected: "8Bitdo Ultimate 2 Wireless Controller", actual: pads[1].Name);
        Assert.True(condition: pads[0].SendsFaceButtonsByLabel);
        Assert.False(condition: pads[2].SendsFaceButtonsByLabel);
    }
    [InlineData("ps4", GamepadType.PlayStation5)]
    [InlineData("joyconpair", GamepadType.SwitchPro)]
    [InlineData("xbox360", GamepadType.XboxOne)]
    [InlineData("standard", GamepadType.Unknown)]
    [Theory]
    public void Steams_own_family_name_places_a_controller_with_an_unknown_identity(string type, GamepadType expected) =>
        Assert.Equal(expected: expected, actual: SteamPadListing.Parse(text: $"[slot 0]\nname=x\nVID=0x1111\nPID=0x2222\ntype={type}\r\n")[0].Family);
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[slot x]\nVID=oops\n=\n[slot 1")]
    [Theory]
    public void A_missing_or_broken_listing_names_nothing(string? text) => Assert.Empty(collection: SteamPadListing.Parse(text: text));
    [Fact]
    public void The_ignore_list_withholds_and_the_exceptions_list_outranks_it() {
        var steam = Nodes.LaunchedBySteam();

        Assert.True(condition: (steam.IsLaunched && steam.AllowsVirtualPads));
        Assert.True(condition: steam.Withholds(productId: 0x1205, vendorId: 0x28DE));
        Assert.True(condition: steam.Withholds(productId: 0x11E0, vendorId: 0x28DE));
        Assert.False(condition: steam.Withholds(productId: 0x0001, vendorId: 0x1234));

        var only = Nodes.LaunchedBySteam(("SDL_GAMECONTROLLER_IGNORE_DEVICES_EXCEPT", "0x054c/0x0ce6"));

        Assert.False(condition: only.Withholds(productId: 0x0CE6, vendorId: 0x054C));
        Assert.True(condition: only.Withholds(productId: 0x0001, vendorId: 0x1234));
    }
    [Fact]
    public void A_list_can_be_a_file() {
        var steam = Nodes.Environment(
            file: static path => ((path == "/tmp/pads") ? "0x045e/0x028e,\n0x054c/0x0ce6" : null),
            variables: new Dictionary<string, string?> { ["SDL_GAMECONTROLLER_IGNORE_DEVICES"] = "@/tmp/pads" }
        );

        Assert.True(condition: steam.Withholds(productId: 0x0CE6, vendorId: 0x054C));
        Assert.False(condition: steam.IsLaunched);
    }
    [InlineData("0", false)]
    [InlineData("00", false)]
    [InlineData("false", false)]
    [InlineData("", false)]
    [InlineData("1", true)]
    [Theory]
    public void Steam_allows_its_pads_by_an_SDL_boolean(string value, bool expected) => Assert.Equal(
        expected: expected,
        actual: Nodes.LaunchedBySteam(("SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD", value)).AllowsVirtualPads
    );
    [Fact]
    public void Only_Steams_settings_say_that_Steam_Input_is_off() {
        const string Off = "\"UserLocalConfigStore\"\n{\n\t\"friends\"\n\t{\n\t\t\"apps\" \"3996473244\"\n\t}\n\t\"Apps\"\n\t{\n\t\t\"10\"\n\t\t{\n\t\t\t\"UseSteamControllerConfig\"\t\t\"0\"\n\t\t}\n\t\t\"3996473244\"\n\t\t{\n\t\t\t\"name\"\t\t\"a \\\"quoted\\\" { name\"\n\t\t\t\"UseSteamControllerConfig\"\t\t\"0\"\n\t\t}\n\t}\n}\n";
        var steam = Nodes.LaunchedBySteam();
        var off = steam.TurnedOffBy(settings: Off);

        Assert.False(condition: off.AllowsVirtualPads);
        Assert.False(condition: off.Withholds(productId: 0x1205, vendorId: 0x28DE));
        Assert.True(condition: off.IsLaunched);
        // On, on by default, another game's setting, and no file at all.
        Assert.Same(expected: steam, actual: steam.TurnedOffBy(settings: Off.Replace(newValue: "\"2\"\n\t\t}\n\t}", oldValue: "\"0\"\n\t\t}\n\t}")));
        Assert.Same(expected: steam, actual: steam.TurnedOffBy(settings: Off.Replace(newValue: "99", oldValue: "3996473244")));
        Assert.Same(expected: steam, actual: steam.TurnedOffBy(settings: null));
    }
    [Fact]
    public void A_non_Steam_shortcut_under_its_signed_id_or_SteamGameId_turns_Steam_Input_off() {
        const string SignedOff = "\"UserLocalConfigStore\"\n{\n\t\"Apps\"\n\t{\n\t\t\"-298494052\"\n\t\t{\n\t\t\t\"UseSteamControllerConfig\"\t\t\"0\"\n\t\t}\n\t}\n}\n";

        var signedOff = Nodes.LaunchedBySteam().TurnedOffBy(settings: SignedOff);

        Assert.False(condition: signedOff.AllowsVirtualPads);
        Assert.False(condition: signedOff.Withholds(productId: 0x1205, vendorId: 0x28DE));

        var fromGameId = Nodes.LaunchedBySteam(("SteamAppId", "0")).TurnedOffBy(settings: SignedOff);

        Assert.False(condition: fromGameId.AllowsVirtualPads);
        Assert.False(condition: fromGameId.Withholds(productId: 0x1205, vendorId: 0x28DE));
    }
    [InlineData("0x28de")]
    [InlineData("0x28de/0x0000")]
    [InlineData("0x0000/0x0000")]
    [InlineData("28de/1205")]
    [Theory]
    public void SDL_matches_only_complete_exact_prefixed_pairs(string list) {
        var ignored = Nodes.LaunchedBySteam(("SDL_GAMECONTROLLER_IGNORE_DEVICES", list));
        var only = Nodes.LaunchedBySteam(("SDL_GAMECONTROLLER_IGNORE_DEVICES_EXCEPT", list));

        Assert.False(condition: ignored.Withholds(productId: 0x1205, vendorId: 0x28DE));
        Assert.True(condition: only.Withholds(productId: 0x1205, vendorId: 0x28DE));
    }
    [Fact]
    public void SDL_pairs_successive_hex_values_regardless_of_the_separator() {
        var steam = Nodes.LaunchedBySteam(("SDL_GAMECONTROLLER_IGNORE_DEVICES", "0x28de:0x1205 0x054c, 0x0CE6\n0x045e"));

        Assert.True(condition: steam.Withholds(productId: 0x1205, vendorId: 0x28DE));
        Assert.True(condition: steam.Withholds(productId: 0x0CE6, vendorId: 0x054C));
        Assert.False(condition: steam.Withholds(productId: 0x0B12, vendorId: 0x045E));
    }
}
