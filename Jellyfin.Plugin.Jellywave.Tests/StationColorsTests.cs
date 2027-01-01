using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Jellywave.Services;
using Xunit;

namespace Jellyfin.Plugin.Jellywave.Tests;

/// <summary>
/// Station colours, card C1: <see cref="StationColors"/> lets a SUB/WAVE theme colour through only when it is made of
/// colour syntax (hex, numbers, the colour functions and spaces, named colours), so a value can never name a URL, a
/// variable or anything else that makes the browser fetch or read something. SUB/WAVE's own check (no <c>;{}&lt;&gt;</c>)
/// lets <c>url(...)</c> through. <see cref="StationColors.Resolve"/> keeps the six tokens the card uses.
/// </summary>
public class StationColorsTests
{
    /// <summary>Every shape of colour value in the demo station's themes and SUB/WAVE's built-ins (read 2027-01-01).</summary>
    [Theory]
    [InlineData("#00838a")]
    [InlineData("#fff")]
    [InlineData("#ffff")]
    [InlineData("#FF6201")]
    [InlineData("#11223344")]
    [InlineData("oklch(0.62 0.22 25)")]
    [InlineData("oklch(0.5 0 0)")]
    [InlineData("rgba(0, 0, 0, 0.05)")]
    [InlineData("rgba(0, 6, 3, 0.60)")]
    [InlineData("color-mix(in oklab, #f3efe6 92%, #161412)")]
    [InlineData("color-mix(in oklab, oklch(0.62 0.22 25) 12%, #f3efe6)")]
    [InlineData("rgb(255 98 1 / 30%)")]
    [InlineData("hsl(200deg 50% 40%)")]
    [InlineData("hsl(0.5turn 50% 40% / .5)")]
    [InlineData("lab(52.2345% 40.1645 59.9971)")]
    [InlineData("color(display-p3 1 0.5 0)")]
    [InlineData("color-mix(in oklch longer hue, red, blue)")]
    [InlineData("oklch(0.7 none 120)")]
    [InlineData("white")]
    [InlineData("RebeccaPurple")]
    [InlineData("transparent")]
    [InlineData("  #abc  ")]
    public void A_real_colour_passes(string value)
    {
        Assert.True(StationColors.IsColor(value), value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("url(https://tracker.example/p.gif)")]
    [InlineData("URL(x)")]
    [InlineData("var(--accent)")]
    [InlineData("env(safe-area-inset-top)")]
    [InlineData("attr(data-x)")]
    [InlineData("image-set(x 1x)")]
    [InlineData("linear-gradient(red, blue)")]
    [InlineData("expression(alert(1))")]
    [InlineData("red; background: url(x)")]
    [InlineData("red}body{display:none")]
    [InlineData("\"red\"")]
    [InlineData("'red'")]
    [InlineData("\\72 ed")]
    [InlineData("red !important")]
    [InlineData("<script>")]
    [InlineData("reddish")]
    [InlineData("#12")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("#ggg")]
    [InlineData("#fffred")]
    [InlineData("rgb(. 1 2)")]
    [InlineData("(")]
    [InlineData("))))")]
    [InlineData(", / ,")]
    [InlineData("rgb(1, 2, 3)\nx")]
    [InlineData("calc(1px + 2px)")]
    [InlineData("12px")]
    public void Anything_else_is_refused(string? value)
    {
        Assert.False(StationColors.IsColor(value), value ?? "(null)");
    }

    [Fact]
    public void A_value_longer_than_the_limit_is_refused()
    {
        var atLimit = "rgba(" + new string(' ', StationColors.MaxValueLength - 11) + "0,0,0)";
        Assert.Equal(StationColors.MaxValueLength, atLimit.Length);
        Assert.True(StationColors.IsColor(atLimit));
        Assert.False(StationColors.IsColor(atLimit + " "));
    }

    [Fact]
    public void Resolve_keeps_the_six_card_tokens_under_short_names()
    {
        var theme = StationColors.Resolve("classic-light", "light", Tokens(
            ("--bg", "#f3efe6"),
            ("--surface", "#fdfbf4"),
            ("--ink", "#161412"),
            ("--muted", "#6d675e"),
            ("--accent", "oklch(0.62 0.22 25)"),
            ("--line", "rgba(22, 20, 18, 0.22)"),
            ("--accent-2", "oklch(0.5 0.09 235)"),
            ("--display-font", "fraunces"),
            ("--grain", "0.12")));

        Assert.NotNull(theme);
        Assert.Equal("classic-light", theme.Id);
        Assert.Equal("light", theme.Mode);
        Assert.Equal(
            new[] { ("accent", "oklch(0.62 0.22 25)"), ("bg", "#f3efe6"), ("ink", "#161412"), ("line", "rgba(22, 20, 18, 0.22)"), ("muted", "#6d675e"), ("surface", "#fdfbf4") },
            theme.Tokens.OrderBy(t => t.Key, System.StringComparer.Ordinal).Select(t => (t.Key, t.Value)));
    }

    [Fact]
    public void Resolve_trims_values_and_drops_the_ones_that_fail()
    {
        var theme = StationColors.Resolve("t", "dark", Tokens(("--accent", "  #ff0000 "), ("--bg", "url(https://x.example/)"), ("--ink", "var(--x)")));

        Assert.NotNull(theme);
        Assert.Equal("#ff0000", theme.Tokens["accent"]);
        Assert.False(theme.Tokens.ContainsKey("bg"));
        Assert.False(theme.Tokens.ContainsKey("ink"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("url(x)")]
    public void Without_a_usable_accent_there_is_no_theme(string? accent)
    {
        var tokens = new Dictionary<string, string> { ["--bg"] = "#000", ["--ink"] = "#fff" };
        if (accent is not null)
        {
            tokens["--accent"] = accent;
        }

        Assert.Null(StationColors.Resolve("t", "dark", tokens));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Classic")]
    [InlineData("-lead")]
    [InlineData("a_b")]
    [InlineData("a/../b")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")]
    public void An_id_outside_sub_waves_id_rule_gives_no_theme(string? id)
    {
        Assert.Null(StationColors.Resolve(id, "dark", Tokens(("--accent", "#f00"))));
        Assert.False(StationColors.IsThemeId(id));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("classic-light")]
    [InlineData("abcdefghijklmnopqrstuvwxyz012345")]
    public void An_id_inside_the_rule_is_kept(string id)
    {
        Assert.True(StationColors.IsThemeId(id));
        Assert.Equal(id, StationColors.Resolve(id, "dark", Tokens(("--accent", "#f00")))!.Id);
    }

    [Theory]
    [InlineData("light", "light")]
    [InlineData("dark", "dark")]
    [InlineData("Dark", null)]
    [InlineData("sepia", null)]
    [InlineData(null, null)]
    public void Mode_is_light_dark_or_nothing(string? mode, string? expected)
    {
        Assert.Equal(expected, StationColors.Resolve("t", mode, Tokens(("--accent", "#f00")))!.Mode);
    }

    private static Dictionary<string, string> Tokens(params (string Key, string Value)[] pairs)
        => pairs.ToDictionary(p => p.Key, p => p.Value);
}
