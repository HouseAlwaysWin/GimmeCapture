using System;
using System.Collections.Generic;
using System.Text;
using GimmeCapture.Services.Translation;

namespace GimmeCapture.Tests;

public sealed class PartialTextTests
{
    [Fact]
    public void TheFirstText_IsShownAtOnce_AndTheNextNotBeforeTheInterval()
    {
        var shown = new List<string>();
        var show = PartialText.Every(TimeSpan.FromHours(1), shown.Add)!;

        show(new StringBuilder("  "));
        show(new StringBuilder("Hel"));
        show(new StringBuilder("Hello"));

        Assert.Equal(["Hel"], shown);
    }

    [Fact]
    public void WithNoInterval_EveryTextIsShown()
    {
        var shown = new List<string>();
        var show = PartialText.Every(TimeSpan.Zero, shown.Add)!;

        show(new StringBuilder("Hel"));
        show(new StringBuilder("Hello"));

        Assert.Equal(["Hel", "Hello"], shown);
    }

    [Fact]
    public void WithNobodyToShowItTo_ThereIsNothingToCall() => Assert.Null(PartialText.Every(TimeSpan.Zero, null));
}
