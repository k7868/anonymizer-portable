namespace AnonymizerPortable.Documents;

/// <summary>Фрагмент документа, в котором независимо ищутся сущности.</summary>
public sealed record TextSegment(string Text, string Location);
