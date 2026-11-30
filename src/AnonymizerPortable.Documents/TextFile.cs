using System.Text;

namespace AnonymizerPortable.Documents;

/// <summary>Чтение/запись текста с сохранением кодировки (UTF-8/UTF-16 BOM, иначе UTF-8 или CP1251).</summary>
public static class TextFile
{
    static TextFile()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static string ReadAllText(string path, out Encoding encoding)
    {
        byte[] bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var memory = new MemoryStream())
        {
            stream.CopyTo(memory);
            bytes = memory.ToArray();
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encoding = new UTF8Encoding(true);
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            encoding = Encoding.Unicode;
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            encoding = Encoding.BigEndianUnicode;
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            var strictUtf8 = new UTF8Encoding(false, true);
            var text = strictUtf8.GetString(bytes);
            encoding = new UTF8Encoding(false);
            return text;
        }
        catch (DecoderFallbackException)
        {
            encoding = Encoding.GetEncoding(1251);
            return encoding.GetString(bytes);
        }
    }

    public static string ReadAllText(string path) => ReadAllText(path, out _);

    public static void WriteAllText(string path, string text, Encoding encoding)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, text, encoding);
    }
}
