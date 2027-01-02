using Merch.Core;
using Xunit;

namespace Merch.Tests;

public class CropAspectTests
{
    [Theory]
    [InlineData(1, 600, 600)]
    [InlineData(1.5, 900, 600)]
    [InlineData(2, 1000, 500)]
    [InlineData(.5, 300, 600)]
    public void PresetFitsCenteredInSourcePixels(double ratio, int w, int h)
    {
        var result = CropAspect.Constrain(null, 1000, 600, ratio)!;
        Assert.Equal((1000-w)/2000d, result.Left, 8);
        Assert.Equal((600-h)/1200d, result.Top, 8);
        Assert.Equal(1-result.Left, result.Right, 8);
        Assert.Equal(1-result.Top, result.Bottom, 8);
    }

    [Theory]
    [InlineData(-1,-1)]
    [InlineData(-1,0)]
    [InlineData(-1,1)]
    [InlineData(0,-1)]
    [InlineData(0,1)]
    [InlineData(1,-1)]
    [InlineData(1,0)]
    [InlineData(1,1)]
    public void GripKeepsOppositeAnchorAndClamps(int x, int y)
    {
        var before = new PortraitCrop(.25, .25, .75, .75);
        foreach (double delta in new[] { -5, -.05, .1, 5 })
        {
            var crop = CropAspect.Constrain(before, 1600, 900, 16d/9, x, y, delta*x, delta*y)!;
            Assert.True(crop.IsValid);
            if (x != 0) Assert.Equal(x < 0 ? before.Right : before.Left, x < 0 ? crop.Right : crop.Left, 8);
            if (y != 0) Assert.Equal(y < 0 ? before.Bottom : before.Top, y < 0 ? crop.Bottom : crop.Top, 8);
            Assert.InRange(Math.Abs((crop.Right-crop.Left)*1600 - (crop.Bottom-crop.Top)*1600), 0, 1.4);
        }
    }

    [Fact]
    public void FullFrameAndSinglePixelHaveNoRedundantCrop()
    {
        Assert.Null(CropAspect.Constrain(null, 400, 300, 4d/3));
        Assert.Null(CropAspect.Constrain(null, 1, 1, 1));
    }
}
