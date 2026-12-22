using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace XmcdHistory;

/// <summary>One setting, laid out as in Windows Settings: icon, name and description on the left, its control on the right.</summary>
public sealed partial class SettingCard : ContentControl
{
    public static readonly DependencyProperty GlyphProperty = Text(nameof(Glyph));
    public static readonly DependencyProperty HeaderProperty = Text(nameof(Header));
    public static readonly DependencyProperty DescriptionProperty = Text(nameof(Description));

    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string Description { get => (string)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }

    private static DependencyProperty Text(string name) =>
        DependencyProperty.Register(name, typeof(string), typeof(SettingCard), new PropertyMetadata(""));
}
