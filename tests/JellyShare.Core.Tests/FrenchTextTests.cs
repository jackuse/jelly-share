using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace JellyShare.Core.Tests;

/// <summary>The config page's French: every English text it shows is a key of fr.json, whichever side wrote it.</summary>
public class FrenchTextTests
{
    private static string Read(string path, [CallerFilePath] string here = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "../../src", path));

    private static readonly Dictionary<string, string> French =
        JsonSerializer.Deserialize<Dictionary<string, string>>(Read("Jellyfin.Plugin.JellyShare/Configuration/fr.json"))!;

    private static readonly string Page = Regex.Replace(Read("Jellyfin.Plugin.JellyShare/Configuration/configPage.html"), "<!--.*?-->|<style>.*?</style>", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> PageTexts()
    {
        var html = Page[Page.IndexOf("data-role=\"content\"", StringComparison.Ordinal)..Page.IndexOf("<script", StringComparison.Ordinal)];
        var written = Regex.Matches(html, ">([^<>]*(?:<(b|code)>[^<]*</\\2>[^<>]*)*)<(?!/(?:b|code)>)").Select(m => m.Groups[1].Value.Trim());
        var attributes = Regex.Matches(html, " (?:label|placeholder|title)=\"([^\"]+)\"").Select(m => m.Groups[1].Value);
        return written.Concat(attributes).Where(t => Regex.IsMatch(t, "[A-Za-z]") && !t.StartsWith("http", StringComparison.Ordinal) && t != "Tailscale");
    }

    private static IEnumerable<string> ScriptTexts() =>
        Regex.Matches(Page[Page.IndexOf("<script", StringComparison.Ordinal)..], @"(?<!\w)tr\('((?:[^'\\]|\\.)*)'").Select(m => m.Groups[1].Value.Replace("\\'", "'", StringComparison.Ordinal))
            .Where(t => t != "Hello {0}"); // the example in tr's comment

    /// <summary>What the API answers when it refuses, and the reasons Jelly Share words itself, with {0}, {1}… for its values.</summary>
    private static IEnumerable<string> ServerTexts()
    {
        string[] sources =
        [
            .. new[] { "CircleController", "MembersController", "WizardController" }.Select(c => Read($"Jellyfin.Plugin.JellyShare/Api/{c}.cs")),
            Read("Jellyfin.Plugin.JellyShare/CircleContext.cs"),
            Read("JellyShare.Core/MemberClient.cs"),
            "return " + Regex.Match(Read("JellyShare.Core/CircleSync.cs"), "\"Catalog dropped[^\"]+\"").Value, // a Member's Reason
        ];
        const string Literal = "\"([^\"]+)\"";
        return sources
            .SelectMany(s => Regex.Matches(s, $@"(?:(?:BadRequest|Conflict)\(|=> |return |ServerProbe\(false, null, null, (?:ex is JsonException \? |string\.Create\(CultureInfo\.InvariantCulture, )?)\$?{Literal}"))
            .Select(m => m.Groups[1].Value)
            .Where(t => t.Contains(' ', StringComparison.Ordinal))
            .Select(t =>
            {
                var n = 0;
                return Regex.Replace(t, @"\{[^}]+\}", _ => $"{{{n++}}}");
            });
    }

    [Fact]
    public void Every_text_has_its_french()
    {
        var all = PageTexts().Concat(ScriptTexts()).Concat(ServerTexts()).Distinct().ToList();

        Assert.Contains("Sync now", all);
        Assert.Contains("No Jellyfin answered at {0}: {1}", all);
        Assert.Contains("no answer after {0} seconds", all);
        Assert.Contains(all, t => t.Contains("<b>Share</b>", StringComparison.Ordinal));
        Assert.True(all.All(French.ContainsKey), "No French for:\n" + string.Join("\n", all.Where(t => !French.ContainsKey(t))));
    }

    [Fact]
    public void No_french_is_left_over_from_a_text_that_changed() =>
        Assert.Empty(French.Keys.Except(PageTexts().Concat(ScriptTexts()).Concat(ServerTexts())));

    [Fact]
    public void The_french_keeps_every_value_and_tag() =>
        Assert.All(French, t => Assert.Equal(Marks(t.Key), Marks(t.Value)));

    private static List<string> Marks(string text) =>
        Regex.Matches(text, @"\{\d\}|</?(?:b|code)>").Select(m => m.Value).Order(StringComparer.Ordinal).ToList();
}
