using Merch.Core;
using Xunit;

namespace Merch.Tests;

public class ParameterTests
{
    [Theory]
    [InlineData("120+30", 150)]
    [InlineData("500 / 2 px", 250)]
    [InlineData("1.2×1.5", 1.8)]
    [InlineData("-(2+3)*4+5", -15)]
    [InlineData("3+4*2", 11)]
    [InlineData("150÷(2+1)%", 50)]
    [InlineData("-2.5e-1°", -.25)]
    [InlineData("−2 * -3", 6)]
    public void EvaluatesArithmeticAndUnits(string text, double expected)
    {
        Assert.True(ParameterInput.TryEvaluate(text, out var result));
        Assert.Equal(expected, result, 10);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("1e999")]
    [InlineData("1/0")]
    [InlineData("1/(5-5)")]
    [InlineData("(1+2")]
    [InlineData("1.2.3")]
    [InlineData("2*")]
    [InlineData("2 1")]
    [InlineData("sqrt(16)")]
    [InlineData("")]
    public void RejectsIncompleteAndInvalidDrafts(string text) => Assert.False(ParameterInput.TryEvaluate(text, out _));

    [Fact]
    public void RejectsLongExpressions() => Assert.False(ParameterInput.TryEvaluate(new string('1', 97), out _));

    [Fact]
    public void ModifiersFollowDisplayUnits()
    {
        Assert.Equal(1, ParameterInput.Step(1, false, false, false));
        Assert.Equal(10, ParameterInput.Step(1, true, false, false));
        Assert.Equal(.1, ParameterInput.Step(1, false, true, false));
        Assert.Equal(1, ParameterInput.Step(1, false, true, true));
        Assert.Equal(.001, ParameterInput.Step(.01, false, true, false), 8);
    }

    [Fact]
    public void SamplesRgbaAtVisiblePixelsOnly()
    {
        var image = new RgbaBuffer(2, 2, [1,2,3,255, 255,0,0,0, 255,255,0,128, 0,4,255,255]);
        Assert.Equal("#010203", ParameterInput.Sample(image, 0, 0));
        Assert.Equal("#ffff00", ParameterInput.Sample(image, .49, .5));
        Assert.Equal("#0004ff", ParameterInput.Sample(image, .999, .999));
        Assert.Null(ParameterInput.Sample(image, .5, 0));
        Assert.Null(ParameterInput.Sample(image, 1, .5));
        Assert.Null(ParameterInput.Sample(image, -.01, 0));
        Assert.Null(ParameterInput.Sample(image, double.NaN, 0));
        Assert.Null(ParameterInput.Sample(new(12,12,[]), 0, 0));
    }
}
