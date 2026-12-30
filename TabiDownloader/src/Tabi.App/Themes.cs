using System.Windows;
using System.Windows.Media;

namespace Tabi.App;

public static class Themes
{
    public static bool IsLight { get; private set; }

    /// <summary>Replaces the colour resources; DynamicResource references update at once.</summary>
    public static void Apply(bool light)
    {
        IsLight = light;
        (string Key, string Dark, string Light)[] colours =
        [
            ("Secondary", "#202124", "#FFFFFF"), ("Bg", "#121212", "#F2F3F5"), ("Card", "#1E1E1E", "#FFFFFF"),
            ("Fg", "#FFFFFF", "#202124"), ("Muted", "#9AA0A6", "#5F6368"), ("Input", "#2C2D31", "#E4E6EA"),
            ("Line", "#44464C", "#C4C7CC"), ("Selected", "#3A2424", "#FBE0DF"),
        ];
        foreach (var (key, dark, bright) in colours)
            Application.Current.Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? bright : dark));
    }
}
