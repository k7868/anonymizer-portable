using System.Globalization;
using System.Text.RegularExpressions;

namespace AnonymizerPortable.Core;

/// <summary>Правило поиска сущности регулярным выражением.</summary>
public sealed record PiiRule(
    EntityType Type,
    Regex Pattern,
    double Confidence,
    Func<string, bool>? Validator = null);

/// <summary>
/// Набор стандартных, публично известных шаблонов PII.
/// Регулярные выражения написаны с нуля и не заимствованы из сторонних продуктов.
/// </summary>
public static class PiiRules
{
    private const RegexOptions Opts =
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    // ФИО должно начинаться с заглавных букв: без IgnoreCase, иначе заголовки
    // вроде «сумма без ндс» ошибочно распознаются как имена.
    private const RegexOptions CaseSensitiveOpts =
        RegexOptions.Compiled | RegexOptions.CultureInvariant;

    public static IReadOnlyList<PiiRule> All { get; } = Build();

    private static List<PiiRule> Build()
    {
        var rules = new List<PiiRule>
        {
            new(EntityType.Email,
                new Regex(@"\b[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,24}\b", Opts),
                0.99),

            new(EntityType.Phone,
                new Regex(@"(?<!\d)(?:\+7|8)[\s\-\(]*\d{3}[\s\-\)]*\d{3}[\s\-]*\d{2}[\s\-]*\d{2}(?!\d)", Opts),
                0.95),

            new(EntityType.Url,
                new Regex(@"\bhttps?://[^\s<>""']{4,}", Opts),
                0.90),

            new(EntityType.IpAddress,
                new Regex(@"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b", Opts),
                0.90),

            new(EntityType.Snils,
                new Regex(@"\b\d{3}-\d{3}-\d{3}[ -]?\d{2}\b", Opts),
                0.95),

            new(EntityType.BankCard,
                new Regex(@"\b(?:\d[ \-]?){12,18}\d\b", Opts),
                0.80,
                IsLuhnValid),

            new(EntityType.Iban,
                new Regex(@"\b[A-Z]{2}\d{2}[A-Z0-9]{10,30}\b", Opts),
                0.85),

            new(EntityType.Bik,
                new Regex(@"\b04\d{7}\b", Opts),
                0.80),

            new(EntityType.BankAccount,
                new Regex(@"\b\d{20}\b", Opts),
                0.70),

            new(EntityType.Inn,
                new Regex(@"\b(?:\d{12}|\d{10})\b", Opts),
                0.65),

            new(EntityType.Passport,
                new Regex(@"\b\d{2}\s\d{2}\s?(?:№\s?)?\d{6}\b", Opts),
                0.60),

            new(EntityType.Organization,
                new Regex(@"(?:ООО|ОАО|ЗАО|ПАО|АО|ИП|ФГУП|ГУП|МУП|НКО|АНО)\s*[«""][^»""\n]{2,80}[»""]", Opts),
                0.90,
                IsPlausibleOrganization),

            new(EntityType.Organization,
                new Regex(@"(?:Общество с ограниченной ответственностью|Акционерное общество|Публичное акционерное общество|Закрытое акционерное общество|Открытое акционерное общество|Индивидуальный предприниматель)\s+[«""]?[^,;\n]{2,100}", Opts),
                0.85,
                IsPlausibleOrganization),

            new(EntityType.Organization,
                new Regex(@"(?:ООО|ОАО|ЗАО|ПАО|АО|ИП|ФГУП|ГУП|МУП|НКО|АНО)\s+[«""]?[А-ЯЁA-Z0-9][^,;\n]{1,80}", Opts),
                0.80,
                IsPlausibleOrganization),

            // Юридическая форма в конце: «Волга-Трейд ООО», «АВТОАГРЕГАТ ООО», «Князев Эльнур ИП».
            new(EntityType.Organization,
                new Regex(@"[«""]?\s*[А-ЯЁA-Z][А-ЯЁA-Zа-яё0-9\-«»""\s]{1,80}?\s+(?:ООО|ОАО|ЗАО|ПАО|АО|ИП|ФГУП|ГУП|МУП|НКО|АНО)\b(?:\s+(?:ГК|ПФ|НПФ))?", CaseSensitiveOpts),
                0.85,
                IsPlausibleOrganization),

            new(EntityType.Address,
                new Regex(@"(?:г\.|гор\.|город|ул\.|улица|пр-т|проспект|пер\.|переулок|наб\.|набережная|ш\.|шоссе|д\.|дом|кв\.|квартира|оф\.|офис|корп\.|строение)\s*[^,;\n]{1,60}(?:[\s,;]+(?:г\.|гор\.|город|ул\.|улица|пр-т|проспект|пер\.|переулок|наб\.|набережная|ш\.|шоссе|д\.|дом|кв\.|квартира|оф\.|офис|корп\.|строение)\s*[^,;\n]{1,60})+", Opts),
                0.75),

            new(EntityType.Person,
                new Regex(@"\b[А-ЯЁ][а-яё]+(?:-[А-ЯЁ][а-яё]+)*\s+[А-ЯЁ][а-яё]+(?:-[А-ЯЁ][а-яё]+)*\s+[А-ЯЁ][а-яё]+(?:-[А-ЯЁ][а-яё]+)*\b", CaseSensitiveOpts),
                0.65),

            new(EntityType.Person,
                new Regex(@"\b[А-ЯЁ][а-яё]+(?:-[А-ЯЁ][а-яё]+)*\s+[А-ЯЁ]\.\s?[А-ЯЁ]\.", CaseSensitiveOpts),
                0.60),

            new(EntityType.Date,
                new Regex(@"\b\d{1,2}[./-]\d{1,2}[./-]\d{2,4}\b", Opts),
                0.50,
                IsValidDate),

            // ISO-дата: 2026-01-31 (и с временем).
            new(EntityType.Date,
                new Regex(@"\b\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2})?)?\b", Opts),
                0.60,
                IsValidDate),

            // Дата с названием месяца: «12 января 2026».
            new(EntityType.Date,
                new Regex(@"\b\d{1,2}\s+(?:января|февраля|марта|апреля|мая|июня|июля|августа|сентября|октября|ноября|декабря)\s+\d{4}\b", Opts),
                0.55,
                IsValidTextDate)
        };

        return rules;
    }

    /// <summary>
    /// Отсекает «организации» без содержательного названия: «ООО ГК», «АНО 48000» и т. п.
    /// </summary>
    public static bool IsPlausibleOrganization(string candidate)
    {
        var match = Regex.Match(
            candidate,
            @"^(?:ООО|ОАО|ЗАО|ПАО|АО|ИП|ФГУП|ГУП|МУП|НКО|АНО|Общество с ограниченной ответственностью|Акционерное общество|Публичное акционерное общество|Закрытое акционерное общество|Открытое акционерное общество|Индивидуальный предприниматель)\s*[«""]?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        var rest = match.Success ? candidate[match.Length..] : candidate;
        return rest.Count(char.IsLetter) >= 3;
    }

    /// <summary>Проверка, что найденный фрагмент действительно является корректной датой.</summary>
    public static bool IsValidDate(string candidate)
    {
        var value = candidate.Trim();

        // Отбрасываем время, если оно есть.
        var separatorIndex = value.IndexOfAny(new[] { 'T', ' ' });
        if (separatorIndex > 0 && value.Contains(':'))
        {
            value = value[..separatorIndex];
        }

        var parts = value.Split('.', '/', '-');
        if (parts.Length != 3
            || !int.TryParse(parts[0], out var first)
            || !int.TryParse(parts[1], out var second)
            || !int.TryParse(parts[2], out var third))
        {
            return false;
        }

        int day, month, year;
        if (parts[0].Length == 4)
        {
            // ISO: год-месяц-день.
            year = first;
            month = second;
            day = third;
        }
        else
        {
            day = first;
            month = second;
            year = third;
        }

        if (year < 100)
        {
            year += 2000;
        }

        return year is >= 1900 and <= 2100
            && month is >= 1 and <= 12
            && day >= 1
            && day <= DateTime.DaysInMonth(year, month);
    }

    /// <summary>
    /// Мягкая проверка «это похоже на дату» для ячеек с текстом и для колонок,
    /// подписанных как «Дата». Понимает dd.MM.yyyy, dd.MM.yy, ISO, время и «г.».
    /// </summary>
    public static bool IsDateText(string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        var value = candidate.Trim();
        if (IsValidTextDate(value))
        {
            return true;
        }

        var match = Regex.Match(value, @"\d{1,4}[./-]\d{1,2}[./-]\d{1,4}");
        return match.Success && IsValidDate(match.Value);
    }

    private static readonly Dictionary<string, int> MonthNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["января"] = 1, ["февраля"] = 2, ["марта"] = 3, ["апреля"] = 4,
        ["мая"] = 5, ["июня"] = 6, ["июля"] = 7, ["августа"] = 8,
        ["сентября"] = 9, ["октября"] = 10, ["ноября"] = 11, ["декабря"] = 12
    };

    private static readonly string[] MonthNamesGenitive =
    {
        string.Empty, "января", "февраля", "марта", "апреля", "мая", "июня",
        "июля", "августа", "сентября", "октября", "ноября", "декабря"
    };

    /// <summary>
    /// Сдвигает текстовую дату на заданное число дней, сохраняя исходный формат
    /// (dd.MM.yyyy, dd.MM.yy, ISO с временем, «12 января 2026»).
    /// </summary>
    public static bool TryShiftDateText(string text, int days, out string shifted)
    {
        shifted = text;
        if (string.IsNullOrWhiteSpace(text) || days == 0)
        {
            return false;
        }

        var value = text.Trim();

        // Отделяем время: «01.02.26 0:00», «2026-01-31T10:00:00».
        var timeSuffix = string.Empty;
        var separatorIndex = value.IndexOfAny(new[] { 'T', ' ' });
        if (separatorIndex > 0 && value.IndexOf(':', separatorIndex) > 0)
        {
            timeSuffix = value[separatorIndex..];
            value = value[..separatorIndex];
        }

        var iso = Regex.Match(value, @"^(\d{4})-(\d{2})-(\d{2})$");
        if (iso.Success)
        {
            if (!TryBuildDate(
                    int.Parse(iso.Groups[3].Value, CultureInfo.InvariantCulture),
                    int.Parse(iso.Groups[2].Value, CultureInfo.InvariantCulture),
                    int.Parse(iso.Groups[1].Value, CultureInfo.InvariantCulture),
                    out var isoDate))
            {
                return false;
            }

            shifted = isoDate.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + timeSuffix;
            return true;
        }

        var dotted = Regex.Match(value, @"^(\d{1,2})([./-])(\d{1,2})\2(\d{2,4})$");
        if (dotted.Success)
        {
            var dayText = dotted.Groups[1].Value;
            var monthText = dotted.Groups[3].Value;
            var yearText = dotted.Groups[4].Value;
            var year = int.Parse(yearText, CultureInfo.InvariantCulture);
            if (yearText.Length == 2)
            {
                year += 2000;
            }

            if (!TryBuildDate(int.Parse(dayText, CultureInfo.InvariantCulture),
                    int.Parse(monthText, CultureInfo.InvariantCulture), year, out var date))
            {
                return false;
            }

            var separator = dotted.Groups[2].Value;
            var dayFormat = dayText.Length == 2 ? "dd" : "d";
            var monthFormat = monthText.Length == 2 ? "MM" : "M";
            var yearFormat = yearText.Length == 2 ? "yy" : "yyyy";
            shifted = date.AddDays(days)
                    .ToString($"{dayFormat}{separator}{monthFormat}{separator}{yearFormat}", CultureInfo.InvariantCulture)
                + timeSuffix;
            return true;
        }

        var russian = Regex.Match(value, @"^(\d{1,2})\s+([а-яё]+)\s+(\d{4})$", RegexOptions.IgnoreCase);
        if (russian.Success && MonthNames.TryGetValue(russian.Groups[2].Value, out var month))
        {
            if (!TryBuildDate(int.Parse(russian.Groups[1].Value, CultureInfo.InvariantCulture), month,
                    int.Parse(russian.Groups[3].Value, CultureInfo.InvariantCulture), out var date))
            {
                return false;
            }

            var shiftedDate = date.AddDays(days);
            shifted = $"{shiftedDate.Day} {MonthNamesGenitive[shiftedDate.Month]} {shiftedDate.Year}";
            return true;
        }

        return false;
    }

    private static readonly Regex DateInTextPattern = new(
        @"\d{1,4}[./-]\d{1,2}[./-]\d{1,4}(?:[T ]\d{1,2}:\d{2}(?::\d{2})?)?|\d{1,2}\s+(?:января|февраля|марта|апреля|мая|июня|июля|августа|сентября|октября|ноября|декабря)\s+\d{4}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Сдвигает все даты внутри текста, сохраняя остальной текст.</summary>
    public static bool ShiftDatesInText(string text, int days, out string shifted)
    {
        shifted = text;
        if (string.IsNullOrEmpty(text) || days == 0)
        {
            return false;
        }

        var changed = false;
        var result = DateInTextPattern.Replace(text, match =>
        {
            if (TryShiftDateText(match.Value, days, out var replacement))
            {
                changed = true;
                return replacement;
            }

            return match.Value;
        });

        if (!changed)
        {
            return false;
        }

        shifted = result;
        return true;
    }

    private static bool TryBuildDate(int day, int month, int year, out DateTime date)
    {
        date = default;
        if (year is < 1900 or > 2100 || month is < 1 or > 12 || day < 1)
        {
            return false;
        }

        if (day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        date = new DateTime(year, month, day);
        return true;
    }

    /// <summary>Проверка даты с названием месяца: «12 января 2026».</summary>
    public static bool IsValidTextDate(string candidate)
    {
        var parts = candidate.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3
            || !int.TryParse(parts[0], out var day)
            || !MonthNames.TryGetValue(parts[1], out var month)
            || !int.TryParse(parts[2], out var year))
        {
            return false;
        }

        return year is >= 1900 and <= 2100
            && day >= 1
            && day <= DateTime.DaysInMonth(year, month);
    }

    /// <summary>Проверка контрольной суммы банковской карты (алгоритм Луна).</summary>
    public static bool IsLuhnValid(string candidate)
    {
        var digits = new string(candidate.Where(char.IsDigit).ToArray());
        if (digits.Length is < 13 or > 19)
        {
            return false;
        }

        var sum = 0;
        var doubleDigit = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (doubleDigit)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
            doubleDigit = !doubleDigit;
        }

        return sum % 10 == 0;
    }
}
