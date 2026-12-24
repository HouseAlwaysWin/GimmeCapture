using System;
using System.Linq;
using GimmeCapture.Services.Translation;

namespace GimmeCapture.Tests;

public sealed class TranslationChunksTests
{
    private const int Budget = 400;

    [Fact]
    public void AShortText_StaysWhole_WithItsLines()
    {
        const string text = "New File\nOpen Folder\nExit";

        var chunk = Assert.Single(TranslationChunks.Split(text, Budget));

        Assert.Equal(text, chunk.Text);
        Assert.True(chunk.StartsLine);
    }

    [Fact]
    public void ManyLines_AreCutBetweenLines_AndNoneIsLost()
    {
        string text = string.Join('\n', Enumerable.Range(1, 60).Select(i => $"Line {i} of a rather long list of settings"));

        var chunks = TranslationChunks.Split(text, Budget);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.True(chunk.StartsLine));
        Assert.Equal(text, string.Join('\n', chunks.Select(chunk => chunk.Text)));
    }

    [Theory]
    [InlineData("This sentence is here to be repeated. ", ' ')]
    [InlineData("この文は繰り返すためにあります。", '。')]
    public void ALongLine_IsCutAtTheEndOfASentence(string sentence, char separator)
    {
        string line = string.Concat(Enumerable.Repeat(sentence, 80)).Trim();

        var chunks = TranslationChunks.Split(line, Budget);

        Assert.True(chunks.Count > 1);
        Assert.True(chunks[0].StartsLine);
        Assert.All(chunks.Skip(1), chunk => Assert.False(chunk.StartsLine));
        Assert.All(chunks, chunk => Assert.EndsWith(sentence.Trim()[^1..], chunk.Text));
        Assert.All(chunks, chunk => Assert.True(TranslationChunks.EstimateTokens(chunk.Text) <= Budget));
        Assert.Equal(line, string.Join(separator == ' ' ? " " : string.Empty, chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void ALineWithNowhereToCut_IsCutAnyway()
    {
        string line = new('x', 5000);

        var chunks = TranslationChunks.Split(line, Budget);

        Assert.Equal(line, string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Theory]
    [InlineData(512)]
    [InlineData(2048)]
    [InlineData(8192)]
    public void TheLongestPiece_FitsInTheContextWithItsAnswer(int contextSize)
    {
        // The instructions take about 25 tokens for Hy-MT and 72 for TranslateGemma.
        int budget = TranslationChunks.BudgetFor(contextSize);

        Assert.True(80 + budget + TranslationChunks.MaxAnswerTokens(new string('字', budget)) < contextSize);
    }

    [Fact]
    public void ALongText_MayHaveALongAnswer()
    {
        // 929 characters of English were cut off after 192 tokens of their translation, three sentences short.
        Assert.True(TranslationChunks.MaxAnswerTokens(new string('a', 929)) > 700);
        Assert.Equal(56, TranslationChunks.MaxAnswerTokens("Export as JSON"));
    }
}
