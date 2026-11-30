using System.Text;

namespace AnonymizerPortable.Core;

/// <summary>Применяет замены к тексту по найденным диапазонам.</summary>
public static class ReplacementEngine
{
    public static string Apply(string text, IEnumerable<Entity> entities, Func<Entity, string> replacementFactory)
    {
        var ordered = entities.OrderBy(e => e.Start).ToList();
        var builder = new StringBuilder(text.Length + 32);
        var position = 0;

        foreach (var entity in ordered)
        {
            if (entity.Start < position || entity.End > text.Length)
            {
                continue;
            }

            builder.Append(text, position, entity.Start - position);
            builder.Append(replacementFactory(entity));
            position = entity.End;
        }

        builder.Append(text, position, text.Length - position);
        return builder.ToString();
    }

    /// <summary>Удаляет пересекающиеся сущности, оставляя первые по позиции.</summary>
    public static IReadOnlyList<Entity> Normalize(IEnumerable<Entity> entities)
    {
        var result = new List<Entity>();
        var lastEnd = -1;
        foreach (var entity in entities.OrderBy(e => e.Start).ThenByDescending(e => e.Length))
        {
            if (entity.Start >= lastEnd)
            {
                result.Add(entity);
                lastEnd = entity.End;
            }
        }

        return result;
    }
}
