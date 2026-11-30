namespace AnonymizerPortable.Core;

/// <summary>
/// Объединяет результаты нескольких детекторов и разрешает пересечения:
/// при конфликте побеждает сущность с большей уверенностью, затем более длинная.
/// </summary>
public sealed class DetectorPipeline
{
    private readonly IReadOnlyList<IEntityDetector> _detectors;
    private readonly UserRulesStore? _rules;

    public DetectorPipeline(params IEntityDetector[] detectors)
        : this(null, detectors)
    {
    }

    public DetectorPipeline(UserRulesStore? rules, params IEntityDetector[] detectors)
    {
        _rules = rules;
        _detectors = detectors.Length > 0
            ? detectors
            : new IEntityDetector[] { new RegexDetector(), new DictionaryDetector() };
    }

    public IReadOnlyList<IEntityDetector> Detectors => _detectors;

    public IReadOnlyList<Entity> Detect(string text, AnonymizationSettings? settings = null)
    {
        settings ??= new AnonymizationSettings();
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<Entity>();
        }

        var all = new List<Entity>();
        foreach (var detector in _detectors)
        {
            all.AddRange(detector.Detect(text));
        }

        var filtered = all.Where(e =>
            e.Length > 0 &&
            e.Start >= 0 &&
            e.Start + e.Length <= text.Length &&
            settings.EnabledTypes.Contains(e.Type));

        // Сначала разрешаем пересечения (полное ФИО важнее отдельного «Иванов»),
        // и только потом применяем пользовательские запреты.
        var resolved = ResolveOverlaps(filtered);

        return resolved
            .Where(e => !settings.KeepTypes.Contains(e.Type))
            .Where(e => !settings.KeepKeys.Contains(EntityLinker.KeyOf(e)))
            .Where(e => _rules is null || !_rules.ShouldKeep(e))
            .ToList();
    }

    private static IReadOnlyList<Entity> ResolveOverlaps(IEnumerable<Entity> entities)
    {
        var ordered = entities
            .OrderByDescending(e => e.Confidence)
            .ThenByDescending(e => e.Length)
            .ThenBy(e => e.Start)
            .ToList();

        var accepted = new List<Entity>();
        foreach (var candidate in ordered)
        {
            var overlaps = accepted.Any(a => candidate.Start < a.End && a.Start < candidate.End);
            if (!overlaps)
            {
                accepted.Add(candidate);
            }
        }

        return accepted.OrderBy(e => e.Start).ToList();
    }
}
