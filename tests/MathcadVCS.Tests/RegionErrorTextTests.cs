using MathcadVCS.Core;

namespace MathcadVCS.Tests;

public class RegionErrorTextTests
{
    [Fact]
    public void UndefinedVariable_FromLiveMathcad15()
    {
        // Captured from Mathcad 15 for "bad := nope + 1".
        Assert.Equal("undefined variable: nope", RegionErrorText.Format("bad_variable\tdoc_mc_nope\tdoc_mc_nope\t\tvalue_zone\t"));
    }

    [Theory]
    [InlineData(null, "error")]
    [InlineData("", "error")]
    [InlineData("\t\t", "error")]
    [InlineData("some_new_code", "some new code")]
    [InlineData("This variable is undefined.", "This variable is undefined.")]
    public void OtherShapes(string? raw, string expected) => Assert.Equal(expected, RegionErrorText.Format(raw));
}
