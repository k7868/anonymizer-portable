namespace AnonymizerPortable.Core;

/// <summary>Детектор сущностей. Все реализации должны возвращать валидные диапазоны.</summary>
public interface IEntityDetector
{
    string Name { get; }

    IEnumerable<Entity> Detect(string text);
}
