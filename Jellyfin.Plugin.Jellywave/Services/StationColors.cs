using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Text.Json;

namespace Jellyfin.Plugin.Jellywave.Services;

/// <summary>
/// Which SUB/WAVE theme values reach the station page (station colours, card C1). SUB/WAVE checks a theme colour only for
/// <c>;{}&lt;&gt;</c>, so <c>url(...)</c> and <c>var(...)</c> pass there; here a value passes only when every part of it is
/// colour syntax: a hex colour, a number (optionally in <c>deg</c>, <c>grad</c>, <c>rad</c>, <c>turn</c> or <c>%</c>), a
/// comma, a slash, parentheses, whitespace, or a word from <see cref="Words"/> (the colour functions, colour spaces,
/// keywords and named colours). Nothing in such a value can make a browser fetch or read anything. Whether the browser
/// understands it is the page's question (<c>CSS.supports</c>), not this one.
/// </summary>
public static class StationColors
{
    /// <summary>The longest value accepted, as SUB/WAVE's own limit.</summary>
    public const int MaxValueLength = 100;

    /// <summary>The longest theme id, as SUB/WAVE's rule (<c>^[a-z0-9][a-z0-9-]{0,31}$</c>).</summary>
    public const int MaxThemeIdLength = 32;

    /// <summary>The SUB/WAVE tokens the card uses, by their short name on the page.</summary>
    private static readonly (string Token, string Name)[] CardTokens =
    [
        ("--accent", "accent"),
        ("--bg", "bg"),
        ("--surface", "surface"),
        ("--ink", "ink"),
        ("--muted", "muted"),
        ("--line", "line"),
    ];

    private static readonly FrozenSet<string> Units = new[] { "deg", "grad", "rad", "turn" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The colour functions, colour spaces and keywords of CSS Color 4 and 5, and the CSS named colours.</summary>
    private static readonly FrozenSet<string> Words = new[]
    {
        "rgb", "rgba", "hsl", "hsla", "hwb", "lab", "lch", "oklab", "oklch", "color", "color-mix",
        "in", "srgb", "srgb-linear", "display-p3", "a98-rgb", "prophoto-rgb", "rec2020", "xyz", "xyz-d50", "xyz-d65",
        "shorter", "longer", "increasing", "decreasing", "hue", "none", "transparent", "currentcolor",
        "aliceblue", "antiquewhite", "aqua", "aquamarine", "azure", "beige", "bisque", "black", "blanchedalmond", "blue",
        "blueviolet", "brown", "burlywood", "cadetblue", "chartreuse", "chocolate", "coral", "cornflowerblue", "cornsilk",
        "crimson", "cyan", "darkblue", "darkcyan", "darkgoldenrod", "darkgray", "darkgreen", "darkgrey", "darkkhaki",
        "darkmagenta", "darkolivegreen", "darkorange", "darkorchid", "darkred", "darksalmon", "darkseagreen",
        "darkslateblue", "darkslategray", "darkslategrey", "darkturquoise", "darkviolet", "deeppink", "deepskyblue",
        "dimgray", "dimgrey", "dodgerblue", "firebrick", "floralwhite", "forestgreen", "fuchsia", "gainsboro", "ghostwhite",
        "gold", "goldenrod", "gray", "green", "greenyellow", "grey", "honeydew", "hotpink", "indianred", "indigo", "ivory",
        "khaki", "lavender", "lavenderblush", "lawngreen", "lemonchiffon", "lightblue", "lightcoral", "lightcyan",
        "lightgoldenrodyellow", "lightgray", "lightgreen", "lightgrey", "lightpink", "lightsalmon", "lightseagreen",
        "lightskyblue", "lightslategray", "lightslategrey", "lightsteelblue", "lightyellow", "lime", "limegreen", "linen",
        "magenta", "maroon", "mediumaquamarine", "mediumblue", "mediumorchid", "mediumpurple", "mediumseagreen",
        "mediumslateblue", "mediumspringgreen", "mediumturquoise", "mediumvioletred", "midnightblue", "mintcream",
        "mistyrose", "moccasin", "navajowhite", "navy", "oldlace", "olive", "olivedrab", "orange", "orangered", "orchid",
        "palegoldenrod", "palegreen", "paleturquoise", "palevioletred", "papayawhip", "peachpuff", "peru", "pink", "plum",
        "powderblue", "purple", "rebeccapurple", "red", "rosybrown", "royalblue", "saddlebrown", "salmon", "sandybrown",
        "seagreen", "seashell", "sienna", "silver", "skyblue", "slateblue", "slategray", "slategrey", "snow", "springgreen",
        "steelblue", "tan", "teal", "thistle", "tomato", "turquoise", "violet", "wheat", "white", "whitesmoke", "yellow",
        "yellowgreen",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a theme value is made only of colour syntax (see the class summary) and at most
    /// <see cref="MaxValueLength"/> characters long.
    /// </summary>
    /// <param name="value">The value as the station sent it.</param>
    /// <returns>True when the value may reach the page.</returns>
    public static bool IsColor(string? value)
    {
        if (value is null || value.Length > MaxValueLength || string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var i = 0;
        var parts = 0;   // hex colours, numbers and words: punctuation alone is no colour (RA N1)
        while (i < value.Length)
        {
            var c = value[i];
            if (c is ' ' or '\t' or ',' or '/' or '(' or ')')
            {
                i++;
            }
            else if (c == '#')
            {
                var end = i + 1;
                while (end < value.Length && char.IsAsciiHexDigit(value[end]))
                {
                    end++;
                }

                if (end - i - 1 is not (3 or 4 or 6 or 8) || (end < value.Length && char.IsAsciiLetterOrDigit(value[end])))
                {
                    return false;
                }

                i = end;
                parts++;
            }
            else if (char.IsAsciiDigit(c) || c == '.' || ((c is '+' or '-') && i + 1 < value.Length && (char.IsAsciiDigit(value[i + 1]) || value[i + 1] == '.')))
            {
                if (!SkipNumber(value, ref i))
                {
                    return false;
                }

                parts++;
            }
            else if (char.IsAsciiLetter(c))
            {
                var end = i + 1;
                while (end < value.Length && (char.IsAsciiLetterOrDigit(value[end]) || value[end] == '-'))
                {
                    end++;
                }

                if (!Words.Contains(value[i..end]))
                {
                    return false;
                }

                i = end;
                parts++;
            }
            else
            {
                return false;
            }
        }

        return parts > 0;
    }

    /// <summary>Whether an id follows SUB/WAVE's theme id rule: lowercase letters, digits and dashes, not leading with a dash, at most 32.</summary>
    /// <param name="id">The id.</param>
    /// <returns>True when it does.</returns>
    public static bool IsThemeId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxThemeIdLength || id[0] == '-')
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The theme the card may paint: the six card tokens that pass <see cref="IsColor"/>, trimmed, under their short
    /// names, with the mode when it is <c>light</c> or <c>dark</c>.
    /// </summary>
    /// <param name="id">The theme id.</param>
    /// <param name="mode">The mode as sent.</param>
    /// <param name="tokens">The tokens as sent, keyed by CSS property name.</param>
    /// <returns>The theme, or null when the id breaks the rule or no accent passes.</returns>
    public static StationTheme? Resolve(string? id, string? mode, IReadOnlyDictionary<string, string>? tokens)
    {
        if (!IsThemeId(id) || tokens is null)
        {
            return null;
        }

        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (token, name) in CardTokens)
        {
            if (tokens.TryGetValue(token, out var value) && IsColor(value))
            {
                kept[name] = value.Trim();
            }
        }

        if (!kept.ContainsKey("accent"))
        {
            return null;
        }

        return new StationTheme(id!, mode is "light" or "dark" ? mode : null, kept);
    }

    /// <summary>
    /// <see cref="Resolve(string?, string?, IReadOnlyDictionary{string, string}?)"/> for one entry of <c>/api/themes</c>:
    /// tokens that are not JSON strings are dropped.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The theme, or null.</returns>
    public static StationTheme? Resolve(ThemeEntry? entry)
    {
        if (entry?.Tokens is null)
        {
            return null;
        }

        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (token, _) in CardTokens)
        {
            if (entry.Tokens.TryGetValue(token, out var element) && element.ValueKind == JsonValueKind.String)
            {
                strings[token] = element.GetString()!;
            }
        }

        return Resolve(entry.Id, entry.Mode, strings);
    }

    /// <summary>Moves past one number and its optional unit; false when what follows is not a number or a known unit.</summary>
    private static bool SkipNumber(string value, ref int i)
    {
        if (value[i] is '+' or '-')
        {
            i++;
        }

        var digits = 0;
        while (i < value.Length && char.IsAsciiDigit(value[i]))
        {
            i++;
            digits++;
        }

        if (i < value.Length && value[i] == '.')
        {
            i++;
            while (i < value.Length && char.IsAsciiDigit(value[i]))
            {
                i++;
                digits++;
            }
        }

        if (digits == 0)
        {
            return false;
        }

        if (i < value.Length && value[i] == '%')
        {
            i++;
            return true;
        }

        var end = i;
        while (end < value.Length && char.IsAsciiLetter(value[end]))
        {
            end++;
        }

        if (end > i && !Units.Contains(value[i..end]))
        {
            return false;
        }

        i = end;
        return true;
    }
}
