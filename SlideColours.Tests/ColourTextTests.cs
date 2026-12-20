using SlideColours.Ui;
using WpfColors = System.Windows.Media.Colors;

namespace SlideColours.Tests;

public class ColourTextTests
{
    [Fact]
    public void Parse_ReadsHexAndFallsBackWhenTheFileIsWrong()
    {
        var red = ColourText.Parse("#FF0000", WpfColors.White);
        Assert.Equal(255, red.R);
        Assert.Equal(0, red.G);
        Assert.Equal(0, red.B);

        Assert.Equal(WpfColors.White, ColourText.ParseOrWhite("not a colour"));
        Assert.Equal(WpfColors.Black, ColourText.ParseOrBlack(""));
        Assert.Equal("#0A141E", ColourText.ToHex(System.Windows.Media.Color.FromRgb(10, 20, 30)));
    }
}
