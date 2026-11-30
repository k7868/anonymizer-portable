namespace AnonymizerPortable.Core;

/// <summary>Тип персональной сущности.</summary>
public enum EntityType
{
    Person,
    Organization,
    Location,
    Email,
    Phone,
    Inn,
    Snils,
    Passport,
    BankCard,
    Iban,
    BankAccount,
    Bik,
    Address,
    Date,
    Url,
    IpAddress,
    Custom
}

/// <summary>Способ замены найденной сущности.</summary>
public enum AnonymizationMode
{
    /// <summary>Стабильный псевдоним вида [ФИО_1].</summary>
    Pseudonym,

    /// <summary>Маскирование: первая буква/цифра и звёздочки.</summary>
    Mask,

    /// <summary>Необратимый короткий хеш.</summary>
    Hash,

    /// <summary>Полное удаление значения.</summary>
    Redact
}

/// <summary>Найденная сущность в тексте (позиция в символах).</summary>
public sealed record Entity(
    EntityType Type,
    int Start,
    int Length,
    string Value,
    double Confidence,
    string Source)
{
    public int End => Start + Length;

    public EntityRecord ToRecord() => new(Type.ToString(), Start, Length, Value, Confidence, Source);
}

/// <summary>Сериализуемая запись о сущности.</summary>
public sealed record EntityRecord(
    string Type,
    int Start,
    int Length,
    string Value,
    double Confidence,
    string Source);

/// <summary>Настройки обработки.</summary>
public sealed class AnonymizationSettings
{
    public AnonymizationMode Mode { get; set; } = AnonymizationMode.Pseudonym;

    /// <summary>
    /// По умолчанию включены все категории, включая даты. Даты в ячейках Excel
    /// сдвигаются как настоящие даты (тип и сводные сохраняются), текстовые даты
    /// заменяются по выбранному режиму.
    /// </summary>
    public HashSet<EntityType> EnabledTypes { get; set; } = CreateDefaultTypes();

    public static HashSet<EntityType> CreateDefaultTypes() =>
        new(Enum.GetValues<EntityType>());

    /// <summary>Одинаковые значения получают одинаковую замену.</summary>
    public bool KeepConsistency { get; set; } = true;

    /// <summary>Спрашивать пользователя о сомнительных совпадениях.</summary>
    public bool AskOnDoubt { get; set; }

    /// <summary>Порог уверенности, ниже которого совпадение считается сомнительным.</summary>
    public double DoubtThreshold { get; set; } = 0.7;

    /// <summary>Значения, которые пользователь решил не трогать в текущем сеансе.</summary>
    public HashSet<string> KeepKeys { get; set; } = new();

    /// <summary>Типы, которые пользователь решил не трогать в текущем сеансе.</summary>
    public HashSet<EntityType> KeepTypes { get; set; } = new();

    /// <summary>Ручной выбор ячеек, строк и столбцов для принудительного обезличивания.</summary>
    public ManualSelection? Manual { get; set; }

    public AnonymizationSettings Clone() => new()
    {
        Mode = Mode,
        EnabledTypes = new HashSet<EntityType>(EnabledTypes),
        KeepConsistency = KeepConsistency,
        AskOnDoubt = AskOnDoubt,
        DoubtThreshold = DoubtThreshold,
        KeepKeys = new HashSet<string>(KeepKeys),
        KeepTypes = new HashSet<EntityType>(KeepTypes),
        Manual = Manual?.Clone()
    };
}

public static class EntityTypeNames
{
    private static readonly Dictionary<EntityType, string> Map = new()
    {
        [EntityType.Person] = "ФИО",
        [EntityType.Organization] = "ОРГ",
        [EntityType.Location] = "ЛОКАЦИЯ",
        [EntityType.Email] = "EMAIL",
        [EntityType.Phone] = "ТЕЛЕФОН",
        [EntityType.Inn] = "ИНН",
        [EntityType.Snils] = "СНИЛС",
        [EntityType.Passport] = "ПАСПОРТ",
        [EntityType.BankCard] = "КАРТА",
        [EntityType.Iban] = "IBAN",
        [EntityType.BankAccount] = "СЧЁТ",
        [EntityType.Bik] = "БИК",
        [EntityType.Address] = "АДРЕС",
        [EntityType.Date] = "ДАТА",
        [EntityType.Url] = "URL",
        [EntityType.IpAddress] = "IP",
        [EntityType.Custom] = "ДАННЫЕ"
    };

    public static string Of(EntityType type) => Map.TryGetValue(type, out var v) ? v : type.ToString().ToUpperInvariant();

    public static string Of(string typeName) =>
        Enum.TryParse<EntityType>(typeName, true, out var t) ? Of(t) : typeName.ToUpperInvariant();
}
