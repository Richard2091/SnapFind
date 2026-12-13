using System.Windows.Media;
using SnapFind.Core.Themes;
using SnapFind.Platform.Win32;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class ThemeTests
{
    [Fact]
    public void BuiltInThemes_EachThemeDefinesDistinctValidLightAndDarkPalettes()
    {
        Assert.NotEmpty(BuiltInThemes.All);

        foreach (ThemeDefinition theme in BuiltInThemes.All)
        {
            Assert.NotNull(theme.Light);
            Assert.NotNull(theme.Dark);
            Assert.NotEqual(theme.Light.WindowBg, theme.Dark.WindowBg);
            Assert.NotEqual(theme.Light.TextPrimary, theme.Dark.TextPrimary);

            // Verify every color token in both palettes parses cleanly as a WPF Color
            AssertValidHex(theme.Light.WindowBg);
            AssertValidHex(theme.Light.SidebarBg);
            AssertValidHex(theme.Light.MiniBg);
            AssertValidHex(theme.Light.MenuBg);
            AssertValidHex(theme.Light.BorderTopLeft);
            AssertValidHex(theme.Light.BorderMid);
            AssertValidHex(theme.Light.BorderBottomRight);
            AssertValidHex(theme.Light.TextPrimary);
            AssertValidHex(theme.Light.TextSecondary);
            AssertValidHex(theme.Light.TextMuted);
            AssertValidHex(theme.Light.Accent);
            AssertValidHex(theme.Light.HoverBg);
            AssertValidHex(theme.Light.SelectedBg);
            AssertValidHex(theme.Light.FooterBg);
            AssertValidHex(theme.Light.Divider);
            AssertValidHex(theme.Light.WarningText);
            AssertValidHex(theme.Light.ToastText);

            AssertValidHex(theme.Dark.WindowBg);
            AssertValidHex(theme.Dark.SidebarBg);
            AssertValidHex(theme.Dark.MiniBg);
            AssertValidHex(theme.Dark.MenuBg);
            AssertValidHex(theme.Dark.BorderTopLeft);
            AssertValidHex(theme.Dark.BorderMid);
            AssertValidHex(theme.Dark.BorderBottomRight);
            AssertValidHex(theme.Dark.TextPrimary);
            AssertValidHex(theme.Dark.TextSecondary);
            AssertValidHex(theme.Dark.TextMuted);
            AssertValidHex(theme.Dark.Accent);
            AssertValidHex(theme.Dark.HoverBg);
            AssertValidHex(theme.Dark.SelectedBg);
            AssertValidHex(theme.Dark.FooterBg);
            AssertValidHex(theme.Dark.Divider);
            AssertValidHex(theme.Dark.WarningText);
            AssertValidHex(theme.Dark.ToastText);
        }
    }

    [Fact]
    public void ThemeDefinition_Resolve_FollowsSystemByDefaultAndAllowsExplicitLightOrDark()
    {
        ThemeDefinition theme = BuiltInThemes.GetById(BuiltInThemes.DefaultThemeId);

        (ThemePaletteSpec sysLight, bool sysLightIsDark) = theme.Resolve(ThemeColorMode.System, systemIsDark: false);
        Assert.False(sysLightIsDark);
        Assert.Equal(theme.Light, sysLight);

        (ThemePaletteSpec sysDark, bool sysDarkIsDark) = theme.Resolve(ThemeColorMode.System, systemIsDark: true);
        Assert.True(sysDarkIsDark);
        Assert.Equal(theme.Dark, sysDark);

        // Explicit Light overrides dark system
        (ThemePaletteSpec forcedLight, bool forcedLightIsDark) = theme.Resolve(ThemeColorMode.Light, systemIsDark: true);
        Assert.False(forcedLightIsDark);
        Assert.Equal(theme.Light, forcedLight);

        // Explicit Dark overrides light system
        (ThemePaletteSpec forcedDark, bool forcedDarkIsDark) = theme.Resolve(ThemeColorMode.Dark, systemIsDark: false);
        Assert.True(forcedDarkIsDark);
        Assert.Equal(theme.Dark, forcedDark);
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1, true, false)]
    [InlineData(null, false, false)]
    [InlineData(null, true, true)]
    public void SystemThemeDetector_ParseAppsUseLightTheme_MapsZeroToDark(object? regVal, bool fallback, bool expectedDark)
    {
        Assert.Equal(expectedDark, SystemThemeDetector.ParseAppsUseLightTheme(regVal, fallback));
    }

    private static void AssertValidHex(string hex)
    {
        object converted = ColorConverter.ConvertFromString(hex);
        Assert.IsType<Color>(converted);
    }
}
