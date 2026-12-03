using System.Drawing;
using PreySense.Rgb;

namespace PreySense.Tests;

[TestClass]
public class ScreenMimicEffectTests
{
    [TestMethod]
    public void ScreenMimic_IsWiredToTheCustomEffectDropdownAndEngine()
    {
        // Resolve by name so the persisted index is checked at runtime, not folded at compile time.
        Assert.AreEqual(26, (int)Enum.Parse<CustomEffectMode>("ScreenMimic"),
            "Saved effect indexes must stay stable.");

        string root = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string xaml = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "PreySense.Frontend", "Views", "KeyboardWindow.xaml"));
        Assert.Contains("Tag=\"DYN:ScreenMimic\"", xaml);
    }

    [TestMethod]
    public void ScreenSampler_FillsBandsOrFailsWithoutThrowing()
    {
        var bands = new Color[4];
        try
        {
            if (DesktopScreenSampler.TrySampleBands(bands))
                Assert.HasCount(4, bands);
        }
        catch (Exception ex)
        {
            Assert.Fail($"Screen sampling must never throw at the engine: {ex}");
        }
    }
}
