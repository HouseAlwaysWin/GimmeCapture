using GimmeCapture.Services.Core.Infrastructure;

namespace GimmeCapture.Tests;

public class LlamaModelDisplayNamesTests
{
    [Theory]
    [InlineData("hy-mt3-1.8b", "Hy-MT3 1.8B")]
    public void Get_KnownModelId_ReturnsDisplayName(string modelId, string expected)
    {
        Assert.Equal(expected, LlamaModelDisplayNames.Get(modelId));
    }

    [Fact]
    public void Get_UnknownModelId_ReturnsIdItself()
    {
        Assert.Equal("some-custom-model", LlamaModelDisplayNames.Get("some-custom-model"));
    }

    [Fact]
    public void Get_EmptyString_ReturnsEmptyString()
    {
        Assert.Equal(string.Empty, LlamaModelDisplayNames.Get(string.Empty));
    }
}
