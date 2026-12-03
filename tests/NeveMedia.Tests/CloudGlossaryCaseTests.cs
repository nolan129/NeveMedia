using System.Reflection;
using NeveMedia.Application.Ai;

namespace NeveMedia.Tests;

/// <summary>A lower-case glossary target keeps the sentence-opening capital; elsewhere the declared spelling wins.</summary>
public class CloudGlossaryCaseTests
{
    private static readonly Type Cloud = typeof(NeveMedia.Infrastructure.Ai.TextTranslationService).Assembly
        .GetType("NeveMedia.Infrastructure.Ai.CloudGlossary", throwOnError: true)!;

    private static IReadOnlyList<GlossaryMatch> Found() =>
        Glossary.Match("neural network", [new GlossaryEntry("neural network", "mạng nơ ron")], "en", "vi");

    private static string Canonical(string text) =>
        (string)Cloud.GetMethod("CanonicalizeTargets", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [text, Found()])!;

    private static void Require(string text)
    {
        try { Cloud.GetMethod("RequireTargets", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [text, Found()]); }
        catch (TargetInvocationException error) { throw error.InnerException!; }
    }

    [Theory]
    [InlineData("Mạng nơ ron ở đây", "Mạng nơ ron ở đây")]
    [InlineData("Ở đây có Mạng nơ ron", "Ở đây có mạng nơ ron")]
    [InlineData("Xong. Mạng nơ ron chạy, Mạng Nơ Ron dừng", "Xong. Mạng nơ ron chạy, mạng nơ ron dừng")]
    [InlineData("\"Mạng nơ ron\" ở đây", "\"Mạng nơ ron\" ở đây")]
    [InlineData("Dòng một\nMạng nơ ron dòng hai", "Dòng một\nMạng nơ ron dòng hai")]
    [InlineData("mạng nơ ron ở đây", "mạng nơ ron ở đây")]
    public void Canonical_spelling_keeps_the_sentence_opening_capital_only(string input, string expected) =>
        Assert.Equal(expected, Canonical(input));

    [Fact]
    public void Sentence_opening_capital_counts_as_retained_but_other_case_is_a_failure()
    {
        Require("Mạng nơ ron ở đây");
        Require("Có mạng nơ ron");
        var error = Assert.ThrowsAny<Exception>(() => Require("Có Mạng nơ ron"));
        Assert.Equal("GlossaryNotRetained", ((NeveMedia.Application.Ai.TranslationException)error).Code);
        Assert.ThrowsAny<Exception>(() => Require("MẠNG NƠ RON ở đây"));
        Assert.ThrowsAny<Exception>(() => Require("bản dịch khác"));
    }
}
