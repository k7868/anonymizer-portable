namespace AnonymizerPortable.Core;

/// <summary>Детектор на основе набора правил <see cref="PiiRules"/>.</summary>
public sealed class RegexDetector : IEntityDetector
{
    private readonly IReadOnlyList<PiiRule> _rules;

    public RegexDetector(IReadOnlyList<PiiRule>? rules = null)
    {
        _rules = rules ?? PiiRules.All;
    }

    public string Name => "regex";

    public IEnumerable<Entity> Detect(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            yield break;
        }

        foreach (var rule in _rules)
        {
            foreach (System.Text.RegularExpressions.Match match in rule.Pattern.Matches(text))
            {
                if (!match.Success || match.Length == 0)
                {
                    continue;
                }

                var value = match.Value;
                if (rule.Validator is not null && !rule.Validator(value))
                {
                    continue;
                }

                yield return new Entity(rule.Type, match.Index, match.Length, value, rule.Confidence, Name);
            }
        }
    }
}
