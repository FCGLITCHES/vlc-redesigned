using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Data;

namespace VlcRedesign.Controls;

/// <summary>
/// Splits a tooltip like "Library (Ctrl + L)" into its label and its keys, so the ToolTip template can show the
/// shortcut as key chips. ConverterParameter "label" returns the label, "keys" the key list (empty when there is none).
/// Text in brackets that isn't a shortcut ("Copy (diagnostics)") stays in the label.
/// </summary>
public sealed partial class TipText : IValueConverter
{
    private const string Key = @"(?:Ctrl|Shift|Alt|Win|Space|Esc|Enter|Tab|Home|End|Del|F\d{1,2}|[A-Z0-9]|[\[\]+\-=,./])";

    [GeneratedRegex(@"^(?<label>.+?)\s*\((?<keys>" + Key + @"(?:\s*\+\s*" + Key + @")*)\)$")]
    private static partial Regex Shortcut();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool keys = parameter as string == "keys";
        if (value is not string text) return keys ? Array.Empty<string>() : value;
        var m = Shortcut().Match(text.Trim());
        if (!m.Success) return keys ? Array.Empty<string>() : text;
        if (!keys) return m.Groups["label"].Value;
        // "Ctrl + L" → [Ctrl, L]; a bare "+" key ("Zoom in (+)") stays one chip.
        var raw = m.Groups["keys"].Value.Trim();
        return raw == "+" ? ["+"] : raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
