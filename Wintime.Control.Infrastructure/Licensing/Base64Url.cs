// Копия Wintime.Connector.UsrModbus.Licensing (CONN-04, фаза 1). Менять синхронно в обоих репозиториях; совпадение проверяют общие тест-векторы.
namespace Wintime.Control.Infrastructure.Licensing;

/// <summary>base64url без padding (RFC 7515, приложение C).</summary>
public static class Base64Url
{
    public static string Encode(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static bool TryDecode(string text, out byte[] bytes)
    {
        bytes = [];
        if (text.Length == 0) return false;
        foreach (var c in text)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_')) return false;
        var s = text.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
            case 1: return false;
        }
        try { bytes = Convert.FromBase64String(s); return true; }
        catch (FormatException) { return false; }
    }
}
