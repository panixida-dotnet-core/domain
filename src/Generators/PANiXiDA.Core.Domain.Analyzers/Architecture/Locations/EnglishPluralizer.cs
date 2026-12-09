using System.Text.RegularExpressions;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

internal static class EnglishPluralizer
{
    private const string Suffix = "s";
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);
    private static readonly Regex LetterS = new("^([sS])[sS]*$", RegexOptions.None, MatchTimeout);

    private static readonly HashSet<string> Uncountable = new(
    [
        "staff", "training", "equipment", "information", "corn", "milk", "rice", "money",
        "species", "series", "fish", "sheep", "deer", "aircraft", "oz", "tsp",
        "tbsp", "ml", "l", "water", "waters", "semen", "sperm", "bison",
        "grass", "hair", "mud", "elk", "luggage", "moose", "offspring", "salmon",
        "shrimp", "someone", "swine", "trout", "tuna", "corps", "scissors", "means",
        "mail", "pliers", "sheers", "clothes", "apparatus", "chassis", "debris", "metadata",
    ], StringComparer.OrdinalIgnoreCase);

    private static readonly PluralRule[] Rules =
    [
        new("(e)xplosive$", "$1xplosives"),
        new("(v)alve$", "$1alves"),
        new("(c)love$", "$1loves"),
        new("(l)ens$", "$1enses"),
        new("^tie$", "ties"),
        new("^die$", "dice"),
        new("^bus$", "buses"),
        new("^this$", "these"),
        new("^that$", "those"),
        new("^was$", "were"),
        new("^is$", "are"),
        new("^ex$", "exes"),
        new("(c)ache$", "$1aches"),
        new("(p)ersonnel$", "$1ersonnel"),
        new("(z)ombie$", "$1ombies"),
        new("(d)atabase$", "$1atabases"),
        new("(c)urriculum$", "$1urricula"),
        new("(t)ooth$", "$1eeth"),
        new("(f)oot$", "$1eet"),
        new("(w)ave$", "$1aves"),
        new("(g)oose$", "$1eese"),
        new("(m)ove$", "$1oves"),
        new("(g)love$", "$1loves"),
        new("(s)ex$", "$1exes"),
        new("(c)hild$", "$1hildren"),
        new("(h)uman$", "$1umans"),
        new("(m)an$", "$1en"),
        new("(p)erson$", "$1eople"),
        new("(criteri|phenomen)on$", "$1a"),
        new("(alumn|alg|larv|vertebr)a$", "$1ae"),
        new("(hoo|lea|loa|thie)f$", "$1ves"),
        new("(buz|blit|walt)z$", "$1zes"),
        new("(quiz)$", "$1zes"),
        new("^(ox)$", "$1en"),
        new("(^[m|l])ouse$", "$1ice"),
        new("(matr|vert|ind|d)(ix|ex)$", "$1ices"),
        new("(x|ch|ss|sh)$", "$1es"),
        new("([^aeiouy]|qu)y$", "$1ies"),
        new("(hive)$", "$1s"),
        new("(?:([^f])fe|([lr])f)$", "$1$2ves"),
        new("sis$", "ses"),
        new("([dti])um$", "$1a"),
        new("(buffal|tomat|volcan|ech|embarg|her|mosquit|potat|torped|vet)o$", "$1oes"),
        new("(alias|bias|iris|status|campus|apparatus|virus|walrus|trellis)$", "$1es"),
        new("(octop|vir|alumn|fung|cact|foc|hippopotam|radi|stimul|syllab|nucle)us$", "$1i"),
        new("(ax|test)is$", "$1es"),
        new("s$", "s"),
    ];

    internal static string Pluralize(string name)
    {
        var letter = LetterS.Match(name);
        if (letter.Success)
        {
            return letter.Groups[1].Value + Suffix;
        }

        if (Uncountable.Contains(name))
        {
            return name;
        }

        var rule = Rules.FirstOrDefault(candidate => candidate.Pattern.IsMatch(name));
        if (rule is null)
        {
            return name + Suffix;
        }

        var result = rule.Pattern.Replace(name, rule.Replacement);
        return char.IsUpper(name[0]) && char.IsLower(result[0])
            ? char.ToUpperInvariant(result[0]) + result.Substring(1)
            : result;
    }

    private sealed class PluralRule(string pattern, string replacement)
    {
        internal Regex Pattern { get; } = new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
        internal string Replacement { get; } = replacement;
    }
}
