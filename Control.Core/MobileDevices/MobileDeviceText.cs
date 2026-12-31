namespace Control.Core.MobileDevices;

/// <summary>Приведение строк от приложения к виду, который принимает колонка.</summary>
public static class MobileDeviceText
{
    public static string Normalize(string? value, int maxLength)
    {
        if (value is null)
            return string.Empty;

        // PostgreSQL не принимает \0; прочие управляющие символы в названиях тоже не нужны
        var text = string.Concat(value.Where(c => !char.IsControl(c))).Trim();
        if (text.Length <= maxLength)
            return text;

        // не оставляем половину суррогатной пары
        var length = char.IsHighSurrogate(text[maxLength - 1]) ? maxLength - 1 : maxLength;
        return text[..length];
    }
}
