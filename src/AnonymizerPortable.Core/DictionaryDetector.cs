using System.Text.RegularExpressions;

namespace AnonymizerPortable.Core;

/// <summary>
/// Словарный детектор: имена, города и типовые организации.
/// Списки намеренно компактные и расширяются через <see cref="Add"/>.
/// </summary>
public sealed class DictionaryDetector : IEntityDetector
{
    private readonly Dictionary<EntityType, HashSet<string>> _words = new()
    {
        [EntityType.Person] = new(StringComparer.OrdinalIgnoreCase)
        {
            "Александр", "Алексей", "Анатолий", "Андрей", "Антон", "Аркадий", "Артём", "Борис",
            "Вадим", "Валентин", "Валерий", "Василий", "Виктор", "Виталий", "Владимир", "Владислав",
            "Геннадий", "Георгий", "Григорий", "Даниил", "Денис", "Дмитрий", "Евгений", "Егор",
            "Иван", "Игорь", "Илья", "Кирилл", "Константин", "Лев", "Леонид", "Максим", "Марк",
            "Матвей", "Михаил", "Никита", "Николай", "Олег", "Павел", "Пётр", "Роман", "Руслан",
            "Сергей", "Станислав", "Степан", "Тимур", "Фёдор", "Эдуард", "Юрий", "Ярослав",
            "Анна", "Алина", "Алиса", "Алла", "Анастасия", "Анжелика", "Валентина", "Валерия",
            "Варвара", "Вера", "Вероника", "Виктория", "Галина", "Дарья", "Диана", "Ева",
            "Евгения", "Екатерина", "Елена", "Елизавета", "Жанна", "Зоя", "Инна", "Ирина",
            "Карина", "Ксения", "Лариса", "Лидия", "Любовь", "Людмила", "Маргарита", "Марина",
            "Мария", "Надежда", "Наталья", "Нина", "Оксана", "Ольга", "Полина", "Раиса",
            "Светлана", "София", "Тамара", "Татьяна", "Ульяна", "Юлия", "Яна"
        },
        [EntityType.Location] = new(StringComparer.OrdinalIgnoreCase)
        {
            "Москва", "Санкт-Петербург", "Новосибирск", "Екатеринбург", "Казань", "Нижний Новгород",
            "Челябинск", "Самара", "Омск", "Ростов-на-Дону", "Уфа", "Красноярск", "Воронеж",
            "Пермь", "Волгоград", "Краснодар", "Саратов", "Тюмень", "Тольятти", "Ижевск",
            "Барнаул", "Ульяновск", "Иркутск", "Хабаровск", "Ярославль", "Владивосток",
            "Махачкала", "Томск", "Оренбург", "Кемерово", "Новокузнецк", "Рязань", "Астрахань",
            "Пенза", "Липецк", "Тула", "Киров", "Чебоксары", "Калининград", "Брянск", "Курск",
            "Иваново", "Магнитогорск", "Тверь", "Ставрополь", "Сочи", "Белгород", "Сургут"
        }
    };

    private readonly List<(EntityType Type, Regex Pattern)> _compiled = new();

    public DictionaryDetector()
    {
        Rebuild();
    }

    public string Name => "dictionary";

    public void Add(EntityType type, string word)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            return;
        }

        if (!_words.TryGetValue(type, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _words[type] = set;
        }

        if (set.Add(word.Trim()))
        {
            Rebuild();
        }
    }

    private void Rebuild()
    {
        _compiled.Clear();
        foreach (var (type, words) in _words)
        {
            if (words.Count == 0)
            {
                continue;
            }

            var alternation = string.Join("|", words.Select(Regex.Escape));
            _compiled.Add((type, new Regex(
                $@"(?<![\p{{L}}])(?:{alternation})(?![\p{{L}}])",
                RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)));
        }
    }

    public IEnumerable<Entity> Detect(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            yield break;
        }

        foreach (var (type, pattern) in _compiled)
        {
            foreach (Match match in pattern.Matches(text))
            {
                if (match.Success && match.Length > 1)
                {
                    yield return new Entity(type, match.Index, match.Length, match.Value, 0.55, Name);
                }
            }
        }
    }
}
