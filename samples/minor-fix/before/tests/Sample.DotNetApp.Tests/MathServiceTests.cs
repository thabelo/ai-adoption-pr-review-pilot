using Sample.DotNetApp;
using Xunit;

namespace Sample.DotNetApp.Tests;

public class MathServiceTests
{
    private readonly MathService _sut = new();

    [Fact]
    public void Divide_ReturnsQuotient()
    {
        Assert.Equal(2.5, _sut.Divide(5, 2));
    }
}
